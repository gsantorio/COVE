using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Cove.Data.Tls;

/// <summary>Something handed in cannot be used. The message is for the administrator, as it is.</summary>
public sealed class CertificateRefusedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// What COVE asks of its own certificate and of an authority it is told to trust: makes requests, reads what an administrator hands in, and says in plain
/// words what is wrong. Everything read here can be hostile, so it is measured before it is parsed, and parsed by .NET alone.
/// </summary>
public static class ServerCertificates
{
    public const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";
    /// <summary>The routes take no more than this in one request, JSON and all.</summary>
    public const int MostBody = 256 * 1024;
    public const int MostNames = 50, MostInChain = 10, MostAuthoritiesAtOnce = 100, MostText = 64 * 1024, MostAuthorityText = 240 * 1024, MostPkcs12 = 128 * 1024;
    private const int MostCertificateBytes = 16 * 1024;
    /// <summary>An authority of an organization often needs weeks.</summary>
    public const int ExpiringDays = 30;

    /// <summary>MD2, MD5 and SHA-1, with RSA and ECDSA: no browser accepts them any more.</summary>
    private static readonly HashSet<string> WeakSignatures = ["1.2.840.113549.1.1.2", "1.2.840.113549.1.1.4", "1.2.840.113549.1.1.5", "1.3.14.3.2.29", "1.2.840.10045.4.1"];

    public sealed record Info(IReadOnlyList<string> Names, string Subject, string Issuer, DateTimeOffset NotBefore, DateTimeOffset NotAfter, int DaysLeft, string KeyType, string Fingerprint, bool SelfSigned);

    /// <param name="Leaf">The server's own certificate.</param>
    /// <param name="Others">Its chain, each one signed by the next.</param>
    public sealed record Chain(X509Certificate2 Leaf, IReadOnlyList<X509Certificate2> Others, IReadOnlyList<string> Notes)
    {
        public string ToPem() => string.Join('\n', Others.Prepend(Leaf).Select(c => c.ExportCertificatePem())) + "\n";
    }

    // ---------- Describing ----------

    public static string Fingerprint(X509Certificate2 certificate) => Convert.ToHexStringLower(certificate.GetCertHash(HashAlgorithmName.SHA256));
    public static bool IsSelfSigned(X509Certificate2 c) => c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData);
    public static DateTimeOffset From(X509Certificate2 c) => c.NotBefore.ToUniversalTime();
    public static DateTimeOffset To(X509Certificate2 c) => c.NotAfter.ToUniversalTime();
    public static int DaysLeft(X509Certificate2 c, DateTimeOffset now) => (int)Math.Floor((To(c) - now).TotalDays);

    /// <summary>
    /// The authority that ends before the certificate does, of those COVE sends with it; browsers refuse COVE from then on. A root does not count: devices use the one they
    /// have. Null when none does.
    /// </summary>
    public static X509Certificate2? EndsFirst(X509Certificate2 c, IEnumerable<X509Certificate2> above) => above.Where(o => !IsSelfSigned(o) && To(o) < To(c)).MinBy(To);

    public static Info Describe(X509Certificate2 c, DateTimeOffset now) => new(NamesOf(c), Name(c.SubjectName), Name(c.IssuerName), From(c), To(c), DaysLeft(c, now), KeyType(c), Fingerprint(c), IsSelfSigned(c));

    /// <summary>What a person knows a certificate by: its common name, else its organization, else all of it.</summary>
    public static string Name(X500DistinguishedName name)
    {
        string? organization = null;
        try
        {
            foreach (var part in name.EnumerateRelativeDistinguishedNames())
            {
                if (part.HasMultipleElements) continue;
                var type = part.GetSingleElementType().Value;
                if (type == "2.5.4.3" && part.GetSingleElementValue() is { Length: > 0 } common) return Tidy(common);
                if (type == "2.5.4.10") organization = part.GetSingleElementValue();
            }
        }
        catch (CryptographicException) { } // a name part that is not text
        return Tidy(string.IsNullOrEmpty(organization) ? name.Name : organization);
    }

    /// <summary>Text out of a certificate, without control characters and characters that turn the direction of the words round.</summary>
    private static string Tidy(string text)
    {
        var clean = new string([.. text.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? ' ' : c)]).Trim();
        return clean.Length == 0 ? "(no name)" : clean.Length > 200 ? clean[..200] : clean;
    }

    /// <summary>The DNS names and IP addresses it is for. No browser looks at the common name, so it does not count here.</summary>
    public static IReadOnlyList<string> NamesOf(X509Certificate2 c)
    {
        if (c.Extensions.FirstOrDefault(e => e.Oid?.Value == "2.5.29.17") is not { } raw) return [];
        try
        {
            var names = new X509SubjectAlternativeNameExtension(raw.RawData);
            return [.. names.EnumerateDnsNames().Select(Tidy).Concat(names.EnumerateIPAddresses().Select(a => a.ToString())).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (CryptographicException) { return []; }
    }

    /// <param name="address">A host name or an IP address, as in the browser's address.</param>
    public static bool Covers(X509Certificate2 c, string address)
    {
        try { return c.MatchesHostname(address.Trim('[', ']'), allowWildcards: true, allowCommonName: false); }
        catch (Exception e) when (e is CryptographicException or ArgumentException) { return false; }
    }

    public static string KeyType(X509Certificate2 c)
    {
        try
        {
            using var rsa = c.GetRSAPublicKey();
            if (rsa is not null) return $"RSA {rsa.KeySize}";
            using var ec = c.GetECDsaPublicKey();
            if (ec is not null) return Curve(ec) is { } known ? "ECDSA " + known : $"ECDSA, {ec.KeySize} bits";
        }
        catch (Exception e) when (e is CryptographicException or NotSupportedException) { }
        return "another type";
    }

    private static string? Curve(ECDsa key) => key.ExportParameters(false).Curve.Oid?.Value switch { "1.2.840.10045.3.1.7" => "P-256", "1.3.132.0.34" => "P-384", "1.3.132.0.35" => "P-521", _ => null };

    // ---------- Requests ----------

    public static readonly IReadOnlyList<string> KeyTypes = ["ecdsa-p256", "ecdsa-p384", "rsa-3072"];

    public sealed record Organization(string? Name, string? Unit, string? Locality, string? State, string? Country);

    /// <summary>One name as a certificate writes it, or null when it is neither a host name nor an IP address.</summary>
    public static string? HostName(string? text)
    {
        text = text?.Trim().TrimEnd('.') ?? "";
        if (text.Length is 0 or > 253) return null;
        if (text.Contains(':', StringComparison.Ordinal)) return !text.Contains('%', StringComparison.Ordinal) && IPAddress.TryParse(text.Trim('[', ']'), out var six) ? six.ToString() : null;
        if (text.All(c => char.IsAsciiDigit(c) || c == '.')) return IPAddress.TryParse(text, out var four) && four.ToString() == text ? text : null;
        var wildcard = text.StartsWith("*.", StringComparison.Ordinal);
        try { text = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(wildcard ? text[2..] : text).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
        if (text.Length > 250 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') || (wildcard && !text.Contains('.', StringComparison.Ordinal))) return null;
        return wildcard ? "*." + text : text;
    }

    /// <summary>A new key and the request for its certificate. The names must have passed <see cref="HostName"/>.</summary>
    public static (AsymmetricAlgorithm Key, string RequestPem) MakeRequest(IReadOnlyList<string> names, Organization organization, string keyType)
    {
        var subject = new X500DistinguishedNameBuilder();
        // Older tools show it, and it may hold 64 characters. The alternative names below are what counts.
        if (names.FirstOrDefault(n => n.Length <= 64) is { } common) subject.AddCommonName(common);
        if (organization.Unit is { } unit) subject.AddOrganizationalUnitName(unit);
        if (organization.Name is { } name) subject.AddOrganizationName(name);
        if (organization.Locality is { } locality) subject.AddLocalityName(locality);
        if (organization.State is { } state) subject.AddStateOrProvinceName(state);
        if (organization.Country is { } country) subject.AddCountryOrRegion(country);

        CertificateRequest request;
        AsymmetricAlgorithm key;
        var usage = X509KeyUsageFlags.DigitalSignature;
        if (keyType == "rsa-3072")
        {
            var rsa = RSA.Create(3072);
            (key, request) = (rsa, new CertificateRequest(subject.Build(), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            usage |= X509KeyUsageFlags.KeyEncipherment;
        }
        else
        {
            var wide = keyType == "ecdsa-p384";
            var ec = ECDsa.Create(wide ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP256);
            (key, request) = (ec, new CertificateRequest(subject.Build(), ec, wide ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256));
        }
        var alternative = new SubjectAlternativeNameBuilder();
        foreach (var n in names)
        {
            if (IPAddress.TryParse(n, out var ip)) alternative.AddIpAddress(ip);
            else alternative.AddDnsName(n);
        }
        request.CertificateExtensions.Add(alternative.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthentication)], false));
        return (key, request.CreateSigningRequestPem() + "\n");
    }

    public static string KeyFingerprint(AsymmetricAlgorithm key) => Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
    public static string KeyFingerprint(X509Certificate2 c) => Convert.ToHexStringLower(SHA256.HashData(c.PublicKey.ExportSubjectPublicKeyInfo()));

    // ---------- Reading ----------

    /// <summary>
    /// The framework reads the parts of a certificate only when they are asked for, and throws then. So all that COVE will ever ask is asked here, before the certificate is
    /// taken: a date that is no date is refused now and does not break the page that lists it later.
    /// </summary>
    private static X509Certificate2 Whole(X509Certificate2 c)
    {
        try
        {
            _ = (Describe(c, DateTimeOffset.UnixEpoch), KeyFingerprint(c), c.SignatureAlgorithm.Value);
            foreach (var usage in c.Extensions.OfType<X509KeyUsageExtension>()) _ = usage.KeyUsages;
            return c;
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or FormatException) { throw new CryptographicException(e.Message, e); }
    }

    /// <summary>The certificates in a PEM text, each one once.</summary>
    public static List<X509Certificate2> Read(string? pem, int mostText, int most)
    {
        if (string.IsNullOrWhiteSpace(pem)) throw new CertificateRefusedException("no_certificate", "Paste the certificate, or choose its file.");
        if (pem.Length > mostText) throw new CertificateRefusedException("too_large", $"This is larger than {mostText / 1024} KB. Give only certificates.");
        if (pem.Contains("PRIVATE KEY-----", StringComparison.Ordinal)) throw new CertificateRefusedException("private_key_here", "There is a private key in this text. Give only certificates here, and keep the key to yourself.");
        var found = new Dictionary<string, X509Certificate2>(StringComparer.Ordinal);
        var rest = pem.AsSpan();
        var other = false;
        while (PemEncoding.TryFind(rest, out var at))
        {
            if (rest[at.Label] is "CERTIFICATE")
            {
                if (at.DecodedDataLength > MostCertificateBytes) throw new CertificateRefusedException("too_large", $"A certificate in this text is larger than {MostCertificateBytes / 1024} KB.");
                X509Certificate2 c;
                try { c = Whole(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(rest[at.Base64Data].ToString()))); }
                catch (CryptographicException) { throw new CertificateRefusedException("unreadable", "A certificate in this text cannot be read. Copy the whole file, with its BEGIN and END lines."); }
                found.TryAdd(Fingerprint(c), c);
                if (found.Count > most) throw new CertificateRefusedException("too_many", $"There are more than {most} certificates in this text.");
            }
            else if (rest[at.Label] is "CERTIFICATE REQUEST" or "NEW CERTIFICATE REQUEST") throw new CertificateRefusedException("request_here", "This is the certificate request. Send it to your certificate authority, and put in the certificate that comes back.");
            else other = true;
            rest = rest[at.Location.End..];
        }
        if (found.Count == 0) throw new CertificateRefusedException("no_certificate", other ? "There is no readable certificate in this text. Convert a PKCS #7 file (.p7b) to PEM first." : "There is no certificate in this text. A certificate starts with -----BEGIN CERTIFICATE-----.");
        return [.. found.Values];
    }

    /// <summary>Everything COVE asks of its own certificate, except that the key is the right one.</summary>
    /// <param name="given">All that was handed in, in any order.</param>
    /// <param name="wanted">The names that were asked for; empty when COVE made no request.</param>
    public static Chain Check(X509Certificate2 leaf, IReadOnlyList<X509Certificate2> given, IReadOnlyList<string> wanted, DateTimeOffset now)
    {
        if (IsAuthority(leaf)) throw new CertificateRefusedException("is_authority", $"\"{Name(leaf.SubjectName)}\" is the certificate of an authority, not of a server. To trust that authority, add it under \"Certificate authorities this server trusts\".");
        CheckKey(leaf);
        if (!UsagesOf(leaf).Contains(ServerAuthentication)) throw new CertificateRefusedException("not_for_servers", "This is not a server certificate: \"server authentication\" is missing from its extended key usage. Have it issued again with a template for web servers.");
        if (leaf.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } usage && !usage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)) throw new CertificateRefusedException("wrong_key_usage", "\"digitalSignature\" is missing from the key usage of this certificate, and browsers need it. Have it issued again with a template for web servers.");
        CheckTime(leaf, "This certificate", now);
        CheckSignature(leaf);
        var names = NamesOf(leaf);
        if (names.Count == 0) throw new CertificateRefusedException("no_names", "This certificate names no server: it has no subject alternative names. Browsers do not look at the common name. Have it issued again with the names.");
        var missing = wanted.Where(w => !names.Contains(w, StringComparer.OrdinalIgnoreCase) && !(!w.StartsWith('*') && Covers(leaf, w))).ToList();
        if (wanted.Count > 0 && missing.Count == wanted.Count) throw new CertificateRefusedException("other_names", $"This certificate is for {List(names)}, and for none of the names asked for: {List(wanted)}.");

        var notes = new List<string>();
        if (missing.Count > 0) notes.Add($"Your authority left out {List(missing)}. Browsers will warn at {(missing.Count == 1 ? "that address" : "those addresses")}.");
        var (chain, last, rest) = (new List<X509Certificate2>(), leaf, given.Where(c => Fingerprint(c) != Fingerprint(leaf)).ToList());
        while (!IsSelfSigned(last) && rest.FirstOrDefault(c => Signed(c, last)) is { } next)
        {
            rest.Remove(next);
            chain.Add(next);
            last = next;
        }
        if (rest.Count > 0) throw new CertificateRefusedException("broken_chain", $"The chain is broken: \"{Name(rest[0].SubjectName)}\" did not sign \"{Name(last.SubjectName)}\", which names \"{Name(last.IssuerName)}\" as its issuer. Give your certificate and the authorities above it, and nothing else.");
        foreach (var c in chain)
        {
            if (!IsAuthority(c)) throw new CertificateRefusedException("broken_chain", $"The chain is broken: \"{Name(c.SubjectName)}\" is not the certificate of an authority.");
            CheckTime(c, $"The certificate of \"{Name(c.SubjectName)}\" in the chain", now);
            if (!IsSelfSigned(c)) CheckSignature(c);
        }
        if (!IsSelfSigned(last))
            notes.Add(chain.Count == 0
                ? $"No chain came with this certificate. If people's devices do not know \"{Name(leaf.IssuerName)}\", which signed it, browsers will refuse this server. In that case, add the certificate again with its chain below it."
                : $"The chain ends below \"{Name(last.IssuerName)}\". That is right when people's devices know that authority already.");
        if (EndsFirst(leaf, chain) is { } first)
            notes.Add($"The certificate of \"{Name(first.SubjectName)}\" ends on {Day(To(first))}, before this one does. Browsers refuse this server from then on, so get the next one before that day.");
        return new(leaf, chain, notes);
    }

    /// <summary>That the certificate can be trusted as an authority.</summary>
    public static void CheckAuthority(X509Certificate2 c, DateTimeOffset now)
    {
        if (!IsAuthority(c)) throw new CertificateRefusedException("not_an_authority", $"\"{Name(c.SubjectName)}\" is the certificate of one server or person, not of an authority. Add the authority that signed it: \"{Name(c.IssuerName)}\". A certificate for this server belongs under \"This server's certificate\".");
        if (c.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } usage && !usage.KeyUsages.HasFlag(X509KeyUsageFlags.KeyCertSign)) throw new CertificateRefusedException("not_an_authority", $"\"{Name(c.SubjectName)}\" may not sign certificates: \"keyCertSign\" is missing from its key usage.");
        if (To(c) <= now) throw new CertificateRefusedException("expired", $"The certificate of \"{Name(c.SubjectName)}\" ended on {Day(To(c))}. Trusting it would change nothing.");
        CheckKey(c);
        if (!IsSelfSigned(c)) CheckSignature(c); // a root's signature over itself proves nothing, whatever its method
    }

    /// <summary>
    /// That it is one server's own certificate although it says that it is an authority: "openssl req -x509" writes that into everything it makes. Whoever takes the key from
    /// that server could then sign a certificate for any name.
    /// </summary>
    public static bool IsServersOwn(X509Certificate2 c) => IsSelfSigned(c) && (NamesOf(c).Count > 0 || UsagesOf(c).Contains(ServerAuthentication));

    public static bool IsAuthority(X509Certificate2 c)
    {
        try { return c.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault() is { CertificateAuthority: true }; }
        catch (CryptographicException) { return false; }
    }

    private static HashSet<string?> UsagesOf(X509Certificate2 c)
    {
        try { return [.. c.Extensions.OfType<X509EnhancedKeyUsageExtension>().SelectMany(e => e.EnhancedKeyUsages.Cast<Oid>()).Select(o => o.Value)]; }
        catch (CryptographicException) { return []; }
    }

    private static void CheckKey(X509Certificate2 c)
    {
        try
        {
            using var rsa = c.GetRSAPublicKey();
            if (rsa?.KeySize is >= 2048 and <= MostKeyBits) return;
            using var ec = c.GetECDsaPublicKey();
            if (ec is not null && Curve(ec) is not null) return;
        }
        catch (Exception e) when (e is CryptographicException or NotSupportedException) { }
        throw new CertificateRefusedException("weak_key", $"The key type of this certificate cannot be used ({KeyType(c)}). Use RSA from 2048 to 8192 bits, or ECDSA with P-256, P-384 or P-521.");
    }

    private static void CheckTime(X509Certificate2 c, string what, DateTimeOffset now)
    {
        if (To(c) <= now) throw new CertificateRefusedException("expired", $"{what} ended on {Day(To(c))}.");
        if (From(c) > now) throw new CertificateRefusedException("not_yet_valid", $"{what} is valid only from {From(c).ToString("MMMM d, yyyy, HH:mm", CultureInfo.InvariantCulture)} UTC. Wait until then, or check this server's clock.");
    }

    private static void CheckSignature(X509Certificate2 c)
    {
        if (c.SignatureAlgorithm.Value is { } oid && WeakSignatures.Contains(oid)) throw new CertificateRefusedException("weak_signature", $"The certificate of \"{Name(c.SubjectName)}\" is signed with an outdated method (SHA-1 or older), which is not safe any more. Have it issued again with SHA-256 or better.");
    }

    /// <summary>Whether <paramref name="issuer"/> signed <paramref name="child"/>: by name, and by the signature itself.</summary>
    public static bool Signed(X509Certificate2 issuer, X509Certificate2 child)
    {
        if (!issuer.SubjectName.RawData.AsSpan().SequenceEqual(child.IssuerName.RawData)) return false;
        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        // Only the signature is asked about here; the statuses are read below. This decides nothing about trust.
        (policy.TrustMode, policy.RevocationMode, policy.DisableCertificateDownloads, policy.VerificationFlags) = (X509ChainTrustMode.CustomRootTrust, X509RevocationMode.NoCheck, true, X509VerificationFlags.AllFlags);
        (IsSelfSigned(issuer) ? policy.CustomTrustStore : policy.ExtraStore).Add(issuer);
        try { chain.Build(child); }
        catch (CryptographicException) { return false; }
        return chain.ChainElements.Count > 1 && chain.ChainElements[1].Certificate.RawDataMemory.Span.SequenceEqual(issuer.RawDataMemory.Span)
            && !chain.ChainElements.Any(e => e.ChainElementStatus.Any(s => s.Status.HasFlag(X509ChainStatusFlags.NotSignatureValid)));
    }

    // ---------- A key made elsewhere ----------

    public static AsymmetricAlgorithm ReadKey(string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem) || !pem.Contains("PRIVATE KEY-----", StringComparison.Ordinal)) throw new CertificateRefusedException("no_key", "There is no private key in this text. A key starts with -----BEGIN PRIVATE KEY-----.");
        if (pem.Length > MostText) throw new CertificateRefusedException("too_large", $"This is larger than {MostText / 1024} KB. Give only the key.");
        if (pem.Contains("ENCRYPTED", StringComparison.Ordinal)) throw new CertificateRefusedException("key_has_passphrase", "This key has a passphrase. Give the key without one, or a PKCS #12 file (.pfx, .p12) with its passphrase.");
        foreach (var make in new Func<AsymmetricAlgorithm>[] { RSA.Create, ECDsa.Create })
        {
            var key = make();
            try { key.ImportFromPem(pem); }
            catch (Exception e) when (e is CryptographicException or ArgumentException) { key.Dispose(); continue; }
            return Sane(key);
        }
        throw new CertificateRefusedException("unreadable_key", "This key cannot be read. Give one RSA or ECDSA key in PEM form.");
    }

    /// <summary>The largest RSA key anybody uses. Signing with a much larger one takes seconds, so it is refused before COVE does anything with it.</summary>
    private const int MostKeyBits = 8192;

    private static AsymmetricAlgorithm Sane(AsymmetricAlgorithm key)
    {
        if (key is not RSA { KeySize: > MostKeyBits } rsa) return key;
        var bits = rsa.KeySize;
        key.Dispose();
        throw new CertificateRefusedException("weak_key", $"This key is too large ({bits} bits). Use RSA from 2048 to {MostKeyBits} bits, or ECDSA with P-256, P-384 or P-521.");
    }

    /// <summary>What is in a PKCS #12 file: the one certificate with a key, its key, and all certificates.</summary>
    public static (X509Certificate2 Leaf, AsymmetricAlgorithm Key, List<X509Certificate2> All) ReadPkcs12(byte[] file, string? passphrase)
    {
        if (file.Length > MostPkcs12) throw new CertificateRefusedException("too_large", $"This file is larger than {MostPkcs12 / 1024} KB.");
        X509Certificate2Collection found;
        try
        {
            // The framework's own limits on how much work the passphrase may cost stay in force.
            var limits = new Pkcs12LoaderLimits { MaxCertificates = MostInChain, MaxKeys = 1 };
            found = X509CertificateLoader.LoadPkcs12Collection(file, passphrase, X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable, limits);
            foreach (var c in found) Whole(c);
        }
        catch (Pkcs12LoadLimitExceededException) { throw new CertificateRefusedException("too_many", $"This file holds more than one key or more than {MostInChain} certificates, or it takes too much work to open."); }
        catch (CryptographicException) { throw new CertificateRefusedException("unreadable", "This file cannot be opened. Either the passphrase is wrong, or it is not a PKCS #12 file (.pfx, .p12)."); }
        if (found.FirstOrDefault(c => c.HasPrivateKey) is not { } leaf) throw new CertificateRefusedException("no_key", "There is no private key in this file. Export the certificate again together with its key.");
        AsymmetricAlgorithm? key = null;
        try { key = (AsymmetricAlgorithm?)leaf.GetRSAPrivateKey() ?? leaf.GetECDsaPrivateKey(); }
        catch (Exception e) when (e is CryptographicException or NotSupportedException) { }
        return (leaf, Sane(key ?? throw new CertificateRefusedException("unreadable_key", "The key in this file cannot be used. Use an RSA or ECDSA key.")), [.. found]);
    }

    /// <summary>The key signs something, and the certificate's public key confirms it.</summary>
    public static bool Fits(X509Certificate2 c, AsymmetricAlgorithm key)
    {
        var text = RandomNumberGenerator.GetBytes(32);
        try
        {
            using var rsa = c.GetRSAPublicKey();
            using var ec = c.GetECDsaPublicKey();
            return key switch
            {
                RSA one when rsa is not null => rsa.VerifyData(text, one.SignData(text, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                ECDsa one when ec is not null => ec.VerifyData(text, one.SignData(text, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256),
                _ => false,
            };
        }
        catch (Exception e) when (e is CryptographicException or NotSupportedException) { return false; }
    }

    public static X509Certificate2 WithKey(X509Certificate2 c, ReadOnlySpan<byte> pkcs8)
    {
        using var asRsa = c.GetRSAPublicKey();
        if (asRsa is not null)
        {
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(pkcs8, out _);
            return c.CopyWithPrivateKey(rsa);
        }
        using var ec = ECDsa.Create();
        ec.ImportPkcs8PrivateKey(pkcs8, out _);
        return c.CopyWithPrivateKey(ec);
    }

    private static string Day(DateTimeOffset at) => at.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
    private static string List(IReadOnlyList<string> names) => string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" and {names.Count - 5} more" : "");
}
