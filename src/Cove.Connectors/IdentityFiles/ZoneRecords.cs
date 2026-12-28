using System.Globalization;
using System.Text;
using Cove.Connectors.Abstractions;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.IdentityFiles;

/// <summary>
/// The DNSKEY and DS records (RFC 4034, sections 2.2 and 5.3) of a zone file (RFC 1035, section 5) or of what dig prints. Every other record
/// is passed over and nothing of it is kept. $INCLUDE is never followed.
/// </summary>
internal static class ZoneRecords
{
    private const string NotNamed = "The file leaves the domain out of some names. Enter the domain it is about.";

    private sealed class Zone
    {
        public List<IdentityItem> Items { get; } = [];
        public List<string> Uncertainty { get; } = [];
    }

    public static IReadOnlyList<IdentityDocument> Read(string text, string? domain)
    {
        var origin = domain is null ? null : domain.TrimEnd('.').ToLowerInvariant();
        string? owner = null;
        var included = false;
        var zones = new Dictionary<string, Zone>(StringComparer.Ordinal);
        foreach (var (inherits, line) in Lines(text))
        {
            if (line[0].StartsWith('$'))
            {
                if (line[0].Equals("$ORIGIN", StringComparison.OrdinalIgnoreCase) && line.Count > 1) origin = Full(line[1], origin);
                included |= line[0].Equals("$INCLUDE", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inherits) owner = line[0];
            var at = inherits ? 0 : 1;
            while (at < line.Count && IsTimeOrClass(line[at])) at++;
            if (at >= line.Count || line[at].ToUpperInvariant() is not (("DNSKEY" or "DS") and var type)) continue;
            if (owner is null) throw new AdapterDocumentException(ErrorCodes.MissingField, NotNamed);
            var data = line.Skip(at + 1).ToList();
            // dig +short prints the data alone, and a record cut off in the middle has too little of it.
            if (data.Count < 4 || Number(data[0], ushort.MaxValue) is not { } first) throw Damaged(type);
            var name = Full(owner, origin) ?? throw new AdapterDocumentException(ErrorCodes.MissingField, NotNamed);
            if (!zones.TryGetValue(name, out var zone)) zones.Add(name, zone = new());
            if (type == "DNSKEY") zone.Items.Add(Key(first, data, zone.Uncertainty));
            else
            {
                if (Algorithm(data[1]) is not { } algorithm || Number(data[2], byte.MaxValue) is not { } digest) throw Damaged(type);
                var tag = first.ToString(CultureInfo.InvariantCulture);
                zone.Items.Add(new(IdentityKind.Delegation, IdentityUse.Signing, "parentRecord", algorithm.ToString(CultureInfo.InvariantCulture), KeyId: tag));
                zone.Items.Add(new(IdentityKind.Delegation, IdentityUse.Digest, "parentRecord", digest.ToString(CultureInfo.InvariantCulture), KeyId: tag));
            }
        }
        if (zones.Count == 0)
            throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "No DNSKEY or DS record was found, and the file is no SAML metadata, OpenID configuration or key set. That does not show that a domain is unsigned. Save the whole answer of dig, without +short.");
        return [.. zones.Select(z => new IdentityDocument(IdentityOrigin.Dnssec, z.Key, "domain:" + z.Key, z.Value.Items, [],
            included ? [.. z.Value.Uncertainty, "include: the zone file includes another file, which was not read"] : z.Value.Uncertainty))];
    }

    private static AdapterDocumentException Damaged(string type) => new(ErrorCodes.MalformedDocument, $"A {type} record is incomplete or altered.");

    private static IdentityItem Key(int flags, List<string> data, List<string> reasons)
    {
        // The protocol is always 3 (section 2.1.2).
        if (data[1] != "3" || Algorithm(data[2]) is not { } algorithm) throw Damaged("DNSKEY");
        var key = SamlMetadata.Base64(string.Concat(data.Skip(3)));
        if (key is null) reasons.Add("publicKey: left out of the file or not readable, so its size is not known");
        // Bit 15 marks the key that signs the other keys (section 2.1.1), and bit 8 a key that was withdrawn (RFC 5011).
        var role = (flags & 0x80) != 0 ? "revokedKey" : (flags & 1) != 0 ? "keySigningKey" : "zoneSigningKey";
        return new(IdentityKind.Key, IdentityUse.Signing, role, algorithm.ToString(CultureInfo.InvariantCulture),
            KeyBits: key is not null && algorithm is 1 or 5 or 7 or 8 or 10 ? RsaBits(key!) : null, KeyId: key is null || algorithm == 1 ? null : Tag(flags, algorithm, key).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>RFC 3110, section 2: the length of the exponent, the exponent, and the rest is the modulus.</summary>
    private static int? RsaBits(byte[] key)
    {
        var (start, length) = key is [0, var high, var low, ..] ? (3, high << 8 | low) : (1, key[0]);
        return start + length < key.Length ? KeySize.Bits(key.AsSpan(start + length)) : null;
    }

    /// <summary>RFC 4034, appendix B.</summary>
    private static int Tag(int flags, int algorithm, byte[] key)
    {
        long sum = flags + (3 << 8 | algorithm);
        for (var i = 0; i < key.Length; i++) sum += (i & 1) == 0 ? key[i] << 8 : key[i];
        return (int)((sum + (sum >> 16 & 0xFFFF)) & 0xFFFF);
    }

    private static int? Number(string text, int max) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= max ? n : null;
    private static int? Algorithm(string text) => Number(text, byte.MaxValue) ?? AlgorithmRegistry.DnssecAlgorithm(text);

    private static bool IsTimeOrClass(string word) => word.ToUpperInvariant() is "IN" or "CH" or "HS" || char.IsAsciiDigit(word[0]) && word.All(c => char.IsAsciiDigit(c) || "smhdwSMHDW".Contains(c));

    /// <summary>The whole name without its last dot. Null when the file does not say what it hangs under.</summary>
    private static string? Full(string name, string? origin) => name == "." ? "." : name.EndsWith('.') ? name[..^1].ToLowerInvariant()
        : origin is null ? null : name == "@" ? origin : origin == "." ? name.ToLowerInvariant() : $"{name.ToLowerInvariant()}.{origin}";

    /// <summary>One record at a time: brackets join lines, a semicolon starts a comment, and a line that starts with a space has the name of the one before.</summary>
    private static IEnumerable<(bool Inherits, List<string> Words)> Lines(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var (inherits, depth, quoted, start) = (false, 0, false, true);
        void End() { if (word.Length > 0) { words.Add(word.ToString()); word.Clear(); } }
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : '\n';
            if (start) { inherits = c is ' ' or '\t'; start = false; }
            if (c == '\n')
            {
                End();
                // An open quote does not reach over the end of a line here, so one stray mark cannot swallow the rest of the file.
                quoted = false;
                if (depth > 0) continue;
                if (words.Count > 0) { yield return (inherits, words); words = []; }
                start = true;
            }
            else if (c == '\\' && i + 1 < text.Length && text[i + 1] is not ('\r' or '\n')) { word.Append(c).Append(text[++i]); }
            else if (c == '"') quoted = !quoted;
            else if (quoted) word.Append(c);
            else if (c == ';') { End(); while (i + 1 < text.Length && text[i + 1] != '\n') i++; }
            else if (c == '(') { End(); depth++; }
            else if (c == ')') { End(); depth = Math.Max(0, depth - 1); }
            else if (char.IsWhiteSpace(c)) End();
            else word.Append(c);
        }
        if (depth > 0) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "A record is not closed. The file was cut off.");
    }
}
