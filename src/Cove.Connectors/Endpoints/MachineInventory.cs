using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.CycloneDx;
using Cove.Connectors.Parsing;
using Cove.Connectors.Readiness;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Endpoints;

/// <summary>The named cells of one row, for the columns that were asked for. No other column is looked at, so none can reach a record.</summary>
internal sealed class Cells
{
    private const int MaxText = 1000;
    private readonly Dictionary<string, string> _cells = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The names of every column the row had, wanted or not.</summary>
    public HashSet<string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>True when a column that was dropped announced a secret.</summary>
    public bool DroppedSecret { get; private set; }

    public void Add(string column, string? value, IReadOnlySet<string> wanted)
    {
        Columns.Add(column);
        if (!wanted.Contains(column)) { DroppedSecret |= SensitiveText.NamesSecret(column); return; }
        if (value?.Trim() is { Length: > 0 and <= MaxText } text && !text.Any(char.IsControl)) _cells[column] = text;
    }

    public void Add(JsonElement row, IReadOnlySet<string> wanted)
    {
        if (row.ValueKind != JsonValueKind.Object) return;
        foreach (var property in row.EnumerateObject())
            Add(property.Name, property.Value.ValueKind switch { JsonValueKind.String => property.Value.GetString(), JsonValueKind.Number => property.Value.GetRawText(), _ => null }, wanted);
    }

    /// <summary>The first of these columns that holds something.</summary>
    public string? this[params string[] names] => names.Select(n => _cells.GetValueOrDefault(n)).FirstOrDefault(v => v is not null);

    /// <summary>A file that holds a private key anywhere, in a column that is read or not, is refused whole.</summary>
    public static void RefusePrivateKey(string text)
    {
        if (text.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase))
            throw new AdapterDocumentException(ErrorCodes.ProhibitedContent, "This file contains a private key. Private keys are never accepted. Export only the columns in the guide.");
    }
}

/// <param name="Name">The product, under a name the catalog of versions knows.</param>
/// <param name="Slot">What a later version of the same thing replaces.</param>
internal sealed record Software(string Name, string Slot, bool System = false);

/// <summary>
/// What one export says about its machines, gathered while the file is read and given out at its end. Only software that decides
/// about quantum-safe key exchange is kept. A machine with several versions of one product keeps the lowest: the one that still needs work.
/// </summary>
internal sealed partial class MachineInventory(string certificateNote)
{
    private sealed record Entry(string Item, Software Software, string? Version, DateTimeOffset At, bool FromList, string Locator);
    private sealed record Found(string Sha1, SortedDictionary<string, string> Attributes, List<string> Uncertainty, DateTimeOffset At, string Locator);

    private sealed class Machine(string name, string locator)
    {
        public string Name => name;
        public string Key { get; } = name.ToLowerInvariant();
        public string Locator => locator;
        public DateTimeOffset At;
        public DateTimeOffset AddressesAt;
        public IReadOnlyList<string> Addresses = [];
        public int NotKept;
        public bool DroppedSecret;
        public Dictionary<(string Slot, string Item), Entry> Software { get; } = [];
        public Dictionary<string, Found> Certificates { get; } = new(StringComparer.Ordinal);
    }

    // A complete list replaces what an older list in the same file said. Queries of one run are seconds apart, runs are hours apart.
    private static readonly TimeSpan OneRun = TimeSpan.FromMinutes(10);
    private readonly SortedDictionary<string, Machine> _machines = new(StringComparer.Ordinal);
    private int _kept;

    [GeneratedRegex(@"\d[\w.\-+]*", RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();
    [GeneratedRegex(@"(?:^|[,/+])\s*CN\s*=\s*(?:""(?<n>[^""]+)""|(?<n>[^,/+]+))", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex CommonNamePart();

    /// <summary>True once any row named a machine.</summary>
    public bool Any => _machines.Count > 0;

    /// <summary>Software of these names is worth keeping: what the catalog judges, and the web servers that borrow their TLS.</summary>
    public static Software? Known(string name)
    {
        // An operating system has one place, so an upgrade replaces the version before it.
        if (PqcCatalog.Current.Products.FirstOrDefault(p => p.Is(name, null, out _)) is { } product)
            return product.Kind == ProductKind.OperatingSystem ? new(name, "os", System: true) : new(name, "software/" + Numbered().Replace(name.ToLowerInvariant(), "").Trim());
        return WebServer().IsMatch(name) ? new(name, "software/" + Numbered().Replace(name.ToLowerInvariant(), "").Trim()) : null;
    }

    [GeneratedRegex(@"^(nginx|haproxy|Apache HTTP Server)( |$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex WebServer();

    /// <summary>Null when the text cannot be the name of one machine.</summary>
    private static bool IsMachineName(string name) => name.Length <= 253 && !name.Any(char.IsWhiteSpace) && !name.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
        && !Guid.TryParse(name, out _) && !IPAddress.TryParse(name, out _);

    private Machine Of(string? name, DateTimeOffset at, Cells row, string locator)
    {
        if (name is null) throw RowRejectedException.Missing("machine name");
        if (!IsMachineName(name)) throw RowRejectedException.Invalid("machine name", "is not the name of one machine, such as server01.example.test");
        if (!_machines.TryGetValue(name.ToLowerInvariant(), out var machine)) _machines[name.ToLowerInvariant()] = machine = new Machine(name, locator);
        if (at > machine.At) machine.At = at;
        machine.DroppedSecret |= row.DroppedSecret;
        return machine;
    }

    /// <summary>Notes the machine alone, and its addresses where the row states them.</summary>
    public void Note(string? name, DateTimeOffset at, Cells row, string locator, string? addresses = null)
    {
        var machine = Of(name, at, row, locator);
        if (addresses is null || at < machine.AddressesAt) return;
        var stated = addresses.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(a => IPAddress.TryParse(a, out var ip) ? ip : null).OfType<IPAddress>()
            .Where(ip => !IPAddress.IsLoopback(ip) && !ip.IsIPv6LinkLocal).Select(ip => ip.ToString()).Distinct().Order(StringComparer.Ordinal).Take(50).ToList();
        (machine.Addresses, machine.AddressesAt) = (stated, at);
    }

    /// <param name="item">What the source calls it: a package or a program.</param>
    /// <param name="fromList">The row is part of a complete list, not one change.</param>
    /// <param name="removed">The source says it is gone.</param>
    public void Install(string? name, DateTimeOffset at, Cells row, string locator, string item, Software? software, string? version, bool fromList = true, bool removed = false)
    {
        var machine = Of(name, at, row, locator);
        if (software is null) { machine.NotKept++; return; }
        if (version is { Length: > 100 }) throw new RowRejectedException(ErrorCodes.LimitExceeded, "Field 'version' is too long.", "version");
        if (software.Name.Length > 200) throw new RowRejectedException(ErrorCodes.LimitExceeded, "Field 'name' is too long.", "name");
        var key = (software.Slot, item);
        var held = machine.Software.GetValueOrDefault(key);
        if (held is not null && (held.At > at || (held.At == at && !removed && !Decides(software, version, held.Version)))) return;
        // An upgrade removes the old version and adds the new one at the same time, in either order.
        if (removed) { if (held is not null && held.Version == version) machine.Software.Remove(key); }
        else { if (!machine.Software.ContainsKey(key)) Count(); machine.Software[key] = new(item, software, version, at, fromList, locator); }
    }

    public void Certificate(string? name, DateTimeOffset at, Cells row, string locator, string? sha1, IEnumerable<(string Name, string? Value)> attributes)
    {
        var print = sha1 is null ? throw RowRejectedException.Missing("fingerprint") : string.Concat(sha1.Where(c => c is not (':' or ' '))).ToLowerInvariant();
        if (print.Length != 40 || !print.All(char.IsAsciiHexDigit)) throw RowRejectedException.Invalid("fingerprint", "is not a SHA-1 fingerprint of 40 hexadecimal digits");
        var machine = Of(name, at, row, locator);
        if (machine.Certificates.GetValueOrDefault(print) is { } held && held.At >= at) return;
        var kept = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["machine"] = machine.Name };
        var uncertainty = new List<string>();
        foreach (var (field, value) in attributes)
            // A certificate can name a person by e-mail address.
            if (value is null) uncertainty.Add($"{field}: not stated");
            else if (value.Contains('@')) uncertainty.Add($"{field}: withheld because it holds an e-mail address");
            else kept[field] = value.Length <= 400 ? value : throw new RowRejectedException(ErrorCodes.LimitExceeded, $"Field '{field}' is too long.", field);
        uncertainty.Add(certificateNote);
        uncertainty.Add("runtime: the certificate is in a store on the machine. That does not show that anything uses it");
        if (!machine.Certificates.ContainsKey(print)) Count();
        machine.Certificates[print] = new(print, kept, uncertainty, at, locator);
    }

    /// <summary>Held until the end of the file, so the number is bounded.</summary>
    private void Count()
    {
        if (++_kept > 500_000) throw new AdapterDocumentException(ErrorCodes.LimitExceeded, "The file names more software and certificates than permitted. Export fewer machines at a time.");
    }

    /// <summary>Whether a version decides over another one of the same thing: the more exact one of a system, the lower one of a product.</summary>
    private static bool Decides(Software software, string? version, string? over)
    {
        var (a, b) = (ProductVersion.Parse(version), ProductVersion.Parse(over));
        if (a is null || b is null) return a is not null && b is null;
        return software.System ? a.Parts.Count > b.Parts.Count : a.AtLeast(b) == false;
    }

    public IEnumerable<NormalizedRecord> Records()
    {
        foreach (var machine in _machines.Values)
        {
            var notes = new List<string>();
            if (machine.NotKept > 0) notes.Add(FormattableString.Invariant($"software: {machine.NotKept} other entries in the export are not kept, because they say nothing about key exchange"));
            if (machine.Addresses.Count == 0) notes.Add("addresses: not stated");
            if (machine.DroppedSecret) notes.Add("secret: a column that names a secret was dropped");
            var asset = new AssetRecord
            {
                NativeKey = machine.Key,
                SourceRevision = "",
                RevisionMethod = "digest",
                ObservedAt = machine.At,
                ContentDigest = "",
                RowLocator = machine.Locator,
                Name = machine.Name,
                Hostnames = [machine.Name],
                Addresses = machine.Addresses,
                Uncertainty = notes,
            };
            yield return Digested(asset, RecordDigest.Asset(asset));

            foreach (var slot in machine.Software.Values.GroupBy(s => s.Software.Slot).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var newest = slot.Where(s => s.FromList).Select(s => s.At).DefaultIfEmpty().Max();
                var current = slot.Where(s => !s.FromList || newest - s.At <= OneRun).OrderBy(s => s.Item, StringComparer.Ordinal).ToList();
                var decided = current.Aggregate((best, next) => Decides(next.Software, next.Version, best.Version) ? next : best);
                var uncertainty = new List<string>();
                if (decided.Version is null) uncertainty.Add("release: not stated");
                var others = current.Select(c => c.Version).OfType<string>().Where(v => v != decided.Version).Distinct().Order(StringComparer.Ordinal).Take(10).ToList();
                if (others.Count > 0) uncertainty.Add($"release: the machine also has {string.Join(", ", others)}. The one that decides about key exchange is on record");
                uncertainty.Add("runtime: an inventory shows an installation only. It does not show that the product runs or which cryptography it uses");
                var deployment = new DeploymentRecord
                {
                    NativeKey = $"{machine.Key}/{slot.Key}",
                    SourceRevision = "",
                    RevisionMethod = "digest",
                    ObservedAt = decided.At,
                    ContentDigest = "",
                    RowLocator = decided.Locator,
                    AssetNativeKey = machine.Key,
                    Product = decided.Software.Name,
                    Release = decided.Version,
                    EvidenceState = EvidenceState.Installed,
                    Uncertainty = uncertainty,
                };
                yield return Digested(deployment, RecordDigest.Deployment(deployment));
            }
            foreach (var found in machine.Certificates.Values.OrderBy(c => c.Sha1, StringComparer.Ordinal))
            {
                var fact = new EvidenceFactRecord
                {
                    NativeKey = $"{machine.Key}/certificate/{found.Sha1}",
                    SourceRevision = "",
                    RevisionMethod = "digest",
                    ObservedAt = found.At,
                    ContentDigest = "",
                    RowLocator = found.Locator,
                    FactKind = FactKinds.InstalledCertificate,
                    SubjectType = FactSubjects.Certificate,
                    SubjectKey = found.Sha1,
                    Attributes = found.Attributes,
                    EvidenceState = EvidenceState.Installed,
                    Uncertainty = found.Uncertainty,
                };
                yield return Digested(fact, Canonical.Digest(("kind", RecordKinds.EvidenceFact), ("nativeKey", fact.NativeKey), ("factKind", fact.FactKind), ("subjectKey", fact.SubjectKey),
                    ("attributes", found.Attributes.Select(a => $"{a.Key}:{a.Value}")), ("evidenceState", fact.EvidenceState)));
            }
        }
    }

    private static NormalizedRecord Digested(NormalizedRecord record, string digest) => record with { SourceRevision = digest, ContentDigest = digest };

    /// <summary>The common name in a distinguished name of either form, or the text itself when it is a bare name.</summary>
    public static string? CommonName(string? name) => name is null ? null : !name.Contains('=') ? name : CommonNamePart().Match(name) is { Success: true } found ? found.Groups["n"].Value.Trim() : null;

    public static string? Serial(string? text)
    {
        if (text is null) return null;
        var digits = string.Concat(text.Where(c => c is not (':' or ' '))).ToLowerInvariant();
        return digits.Length is > 0 and <= 80 && digits.All(char.IsAsciiHexDigit) ? digits.TrimStart('0') is { Length: > 0 } some ? some : "0" : null;
    }

    public static string? Utc(DateTimeOffset? time) => time?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Numbers the records and refusals of one file.</summary>
    public static IEnumerable<AdapterRow> Give(DocumentRun run, IEnumerable<NormalizedRecord> records)
    {
        foreach (var record in records)
            if (run.Begin(out var offset)) yield return AdapterRow.Accept(offset, record);
    }

    /// <summary>Reads one row. A refusal comes back as a rejected row; anything else is held until the end of the file.</summary>
    public static AdapterRow? Take(DocumentRun run, string locator, Action read)
    {
        try { read(); return null; }
        catch (Exception refused) when (refused is RowRejectedException or InvalidOperationException)
        {
            if (!run.Begin(out var offset)) return null;
            return refused is RowRejectedException r ? AdapterRow.Reject(offset, locator, r.Code, r.Message, r.Field)
                : AdapterRow.Reject(offset, locator, ErrorCodes.MalformedRow, "The row contains text that is not valid Unicode.");
        }
    }
}
