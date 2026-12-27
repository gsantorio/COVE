using System.Globalization;
using System.Security.Cryptography;
using Cove.Offline;

namespace Cove.OfflineTool;

/// <summary>Command line for building and checking offline packages. Key material is never written to the console.</summary>
public static class Cli
{
    public const int Ok = 0;
    public const int VerificationFailed = 1;
    public const int UsageError = 2;
    public const int OperationFailed = 3;

    private const string Usage = """
        cove-offline: signed offline packages for COVE

          keygen  --private-key FILE --trust-entry FILE --site CODE [--site CODE ...]
                  --destination INSTANCE/SITE [--destination ...] [--key-id ID] [--days 365]
          build   --private-key FILE --key-id ID --site CODE --source CODE --label TEXT
                  --destination INSTANCE/SITE --out FILE
                  --file FILE --kind ADAPTER --records N [--schema ID] [--as NAME] [--file-source CODE]
                  [--file ... repeated with its own details]
          verify  --trust PATH --instance CODE --site CODE [--replay DIR] [--staging DIR]
                  [--max-age-days 30] PACKAGE
          inspect PACKAGE

        Exit codes: 0 success, 1 package refused, 2 usage error, 3 file, key or trust store problem.
        keygen is for labs and tests. In production keep the signing key in a managed key store.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        try
        {
            switch (args.FirstOrDefault())
            {
                case "keygen": return await KeygenAsync(args[1..], output, ct);
                case "build": return await BuildAsync(args[1..], output, ct);
                case "verify": return await VerifyAsync(args[1..], output, ct);
                case "inspect": return await InspectAsync(args[1..], output, ct);
                case "help" or "--help" or "-h":
                    await output.WriteLineAsync(Usage);
                    return Ok;
                default:
                    await error.WriteLineAsync(Usage);
                    return UsageError;
            }
        }
        catch (UsageException ex)
        {
            await error.WriteLineAsync($"usage error: {ex.Message} Run 'cove-offline help'.");
            return UsageError;
        }
        catch (Exception ex) when (ex is PackageBuildException or TrustStoreException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"error: {ex.Message}");
            return OperationFailed;
        }
        catch (CryptographicException)
        {
            await error.WriteLineAsync("error: The key could not be used.");
            return OperationFailed;
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("error: Cancelled.");
            return OperationFailed;
        }
    }

    private static async Task<int> KeygenAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        var a = new Arguments(args, "private-key", "trust-entry", "site", "destination", "key-id", "days");
        a.NoPositional();
        var (privatePath, trustPath) = (a.Required("private-key"), a.Required("trust-entry"));
        if (a.All("site") is not { Count: > 0 } sites) throw new UsageException("Option --site is required.");
        if (a.All("destination") is not { Count: > 0 } destinations) throw new UsageException("Option --destination is required.");
        var now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var entry = new TrustedKey
        {
            KeyId = a.Optional("key-id") ?? $"{sites[0]}-{Convert.ToHexStringLower(SHA256.HashData(publicKey))[..16]}",
            Algorithm = EcdsaP384Sha384.AlgorithmId,
            PublicKey = publicKey,
            OriginSites = sites,
            Destinations = [.. destinations.Select(Destination)],
            NotBefore = now,
            NotAfter = now.AddDays(a.Days("days", 365)),
            Revoked = false,
        };
        try { _ = new TrustStore([entry]); }
        catch (TrustStoreException ex) { throw new UsageException(ex.Message); }

        var pkcs8 = key.ExportPkcs8PrivateKey();
        var pem = PemEncoding.Write("PRIVATE KEY", pkcs8);
        try
        {
            // The trust entry first: a private key without its entry would be useless and easy to forget.
            await WriteNewAsync(trustPath, ownerOnly: false, w => w.WriteAsync(TrustStore.Serialize([entry]).AsMemory(), ct));
            try
            {
                await WriteNewAsync(privatePath, ownerOnly: true, w => w.WriteLineAsync(pem.AsMemory(), ct));
            }
            catch
            {
                File.Delete(trustPath);
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
            Array.Clear(pem);
        }
        await output.WriteLineAsync($"key ID        {entry.KeyId}");
        await output.WriteLineAsync($"valid until   {Time(entry.NotAfter)}");
        await output.WriteLineAsync($"private key   {privatePath}  (keep at the sending site)");
        await output.WriteLineAsync($"trust entry   {trustPath}  (add to the trust store of the destination)");
        if (OperatingSystem.IsWindows()) await output.WriteLineAsync("Windows: the private key inherits the access list of its folder. Restrict that folder.");
        return Ok;
    }

    private static async Task<int> BuildAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        string[] perFile = ["kind", "records", "schema", "as", "file-source"];
        var a = new Arguments(args, ["private-key", "key-id", "site", "source", "label", "destination", "out", "file", .. perFile]);
        a.NoPositional();
        var request = new PackageRequest
        {
            Site = a.Required("site"),
            Origin = new PackageOrigin { SourceCode = a.Required("source"), Label = a.Required("label") },
            Destination = Destination(a.Required("destination")),
            Files = Inputs(a, perFile),
        };
        var (keyPath, keyId, outPath) = (a.Required("private-key"), a.Required("key-id"), a.Required("out"));

        using var key = await ReadPrivateKeyAsync(keyPath, ct);
        EcdsaP384Signer signer;
        try { signer = new EcdsaP384Signer(keyId, key); }
        catch (ArgumentException ex) { throw new UsageException(ex.ParamName == "keyId" ? "The key ID is not valid." : "The private key is not a P-384 key."); }

        PackageManifest manifest;
        await using (var file = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                manifest = await new PackageBuilder(signer).BuildAsync(request, file, ct);
            }
            catch
            {
                file.Close();
                File.Delete(outPath);
                throw;
            }
        }
        await PrintAsync(manifest, output);
        await output.WriteLineAsync($"written       {outPath}");
        return Ok;
    }

    private static async Task<int> VerifyAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        var a = new Arguments(args, "trust", "instance", "site", "replay", "staging", "max-age-days");
        var path = a.Package();
        var staging = a.Optional("staging");
        var replayPath = a.Optional("replay");
        if (staging is not null && replayPath is null) throw new UsageException("Option --staging needs --replay, so that a package cannot be staged twice.");
        var options = new VerifyOptions
        {
            Identity = new PackageDestination { Instance = a.Required("instance"), Site = a.Required("site") },
            StagingDirectory = staging,
            MaxAge = TimeSpan.FromDays(a.Days("max-age-days", 30)),
        };
        var verifier = new PackageVerifier(TrustStore.Load(a.Required("trust")), replayPath is null ? null : new DirectoryReplayStore(replayPath));

        await using var package = File.OpenRead(path);
        var result = staging is null ? await verifier.VerifyAsync(package, options, ct) : await verifier.VerifyAndStageAsync(package, options, ct);
        foreach (var check in result.Checks)
        {
            var word = check.Outcome switch { CheckOutcome.Passed => "pass", CheckOutcome.Failed => "FAIL", _ => "not run" };
            await output.WriteLineAsync($"{word,-8} {check.Check,-17} {(check.Outcome == CheckOutcome.Failed ? $"{check.Code}: {check.Message}" : "")}".TrimEnd());
        }
        if (!result.Accepted)
        {
            await output.WriteLineAsync($"REFUSED       {result.Failure?.Code}");
            return VerificationFailed;
        }
        await PrintAsync(result.Manifest!, output);
        if (replayPath is null) await output.WriteLineAsync("note          replay was not checked; give --replay to check it");
        await output.WriteLineAsync(result.Staged is { } staged ? $"STAGED        {staged.Directory}" : "VERIFIED      nothing was staged");
        return Ok;
    }

    private static async Task<int> InspectAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        await using var package = File.OpenRead(new Arguments(args).Package());
        var result = await PackageInspector.InspectAsync(package, ct: ct);
        if (result.Manifest is null)
        {
            await output.WriteLineAsync($"REFUSED       {result.ProblemCode}: {result.Problem}");
            return VerificationFailed;
        }
        await output.WriteLineAsync("NOT VERIFIED  this is what the package says about itself; use 'verify' before trusting it");
        await PrintAsync(result.Manifest, output);
        await output.WriteLineAsync($"signature     {(result.HasSignature ? "present, not checked" : "missing")}");
        return Ok;
    }

    private static async Task PrintAsync(PackageManifest m, TextWriter output)
    {
        await output.WriteLineAsync($"package ID    {m.PackageId:D}");
        await output.WriteLineAsync($"created       {Time(m.CreatedAt)}");
        await output.WriteLineAsync($"origin        site {m.Site}, source {m.Origin.SourceCode}, {m.Origin.Label}");
        await output.WriteLineAsync($"destination   {m.Destination.Instance}/{m.Destination.Site}");
        await output.WriteLineAsync($"signing key   {m.Signing.KeyId} ({m.Signing.Algorithm})");
        foreach (var f in m.Files)
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"file          {f.Path}  {f.AdapterKind}  {f.RecordCount} records  {f.Length} bytes  sha256 {f.Sha256}"));
    }

    private static List<PackageInput> Inputs(Arguments a, string[] perFile)
    {
        var groups = new List<(string Path, Dictionary<string, string> Details)>();
        foreach (var (name, value) in a.Options)
        {
            if (name == "file") groups.Add((value, []));
            else if (perFile.Contains(name))
            {
                if (groups.Count == 0) throw new UsageException($"Option --{name} must follow a --file.");
                if (!groups[^1].Details.TryAdd(name, value)) throw new UsageException($"Option --{name} is given twice for one file.");
            }
        }
        if (groups.Count == 0) throw new UsageException("Option --file is required.");
        return [.. groups.Select(g => new PackageInput
        {
            Name = g.Details.GetValueOrDefault("as") ?? Path.GetFileName(g.Path),
            AdapterKind = g.Details.GetValueOrDefault("kind") ?? throw new UsageException("Every --file needs --kind."),
            RecordCount = int.TryParse(g.Details.GetValueOrDefault("records"), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                ? n : throw new UsageException("Every --file needs --records with a whole number."),
            SchemaVersion = g.Details.GetValueOrDefault("schema"),
            SourceCode = g.Details.GetValueOrDefault("file-source"),
            Open = () => File.OpenRead(g.Path),
        })];
    }

    private static PackageDestination Destination(string text) => text.Split('/') is [{ Length: > 0 } instance, { Length: > 0 } site]
        ? new PackageDestination { Instance = instance, Site = site }
        : throw new UsageException("A destination has the form INSTANCE/SITE.");

    private static async Task<ECDsa> ReadPrivateKeyAsync(string path, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
            throw new IOException("The private key file is accessible to other accounts. Restrict it to its owner (mode 0600).");
        var text = (await File.ReadAllTextAsync(path, ct)).ToCharArray();
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(text);
            return key;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new IOException("The private key file does not hold an unencrypted PEM private key.");
        }
        finally
        {
            Array.Clear(text);
        }
    }

    /// <summary>Never replaces a file: overwriting a key would destroy the only copy.</summary>
    private static async Task WriteNewAsync(string path, bool ownerOnly, Func<StreamWriter, Task> write)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (ownerOnly && !OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var writer = new StreamWriter(path, options);
        await write(writer);
    }

    private static string Time(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
