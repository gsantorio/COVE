using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Endpoints;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Osquery;

/// <summary>
/// Reads what osquery answered: the output of <c>osqueryi --json</c>, or the results and snapshot logs of <c>osqueryd</c>. It takes the
/// tables os_version, deb_packages, rpm_packages, programs and certificates and leaves every other row alone. See docs/connectors/osquery.md.
/// </summary>
public sealed partial class OsqueryResultAdapter : IFileAdapter
{
    public const string Kind = "osquery.results";

    /// <summary>The columns that are read. The first five say which machine, when and which table.</summary>
    private static readonly HashSet<string> Wanted = new(StringComparer.OrdinalIgnoreCase)
    {
        "hostname", "addresses", "unix_time", "source_table", "name", "version", "status",
        "ca", "common_name", "issuer", "issuer2", "serial", "sha1", "not_valid_before", "not_valid_after", "key_algorithm", "key_strength", "signing_algorithm",
        // Looked at to leave a person's own certificates out. Never kept.
        "username", "store_location",
    };
    private static readonly HashSet<string> Context = new(StringComparer.OrdinalIgnoreCase) { "hostname", "addresses", "unix_time", "source_table", "name", "version" };
    private static readonly string[] PackageColumns = ["arch", "source", "revision", "status", "maintainer", "section", "priority", "admindir", "release", "epoch", "install_time", "package_group", "vendor", "size"];
    private static readonly string[] ProgramColumns = ["publisher", "install_location", "install_source", "uninstall_string", "identifying_number", "package_family_name", "upgrade_code", "install_date", "language"];

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["osqueryi --json", "osqueryd results log (event, batch, snapshot)"],
        AcceptedContentTypes = ["application/json", "application/x-ndjson", "text/plain"],
        RecordKinds = [RecordKinds.Asset, RecordKinds.Deployment, RecordKinds.EvidenceFact],
        EvidenceStates = [EvidenceState.Installed],
        IdStrategy = "Host name, then the product or the certificate's SHA-1 fingerprint. Revision is a digest of the kept fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "An account that may run osquery on the machine, or read the logs it already writes.",
        HealthCheck = "Each row needs the machine's name and the time of the query.",
        FieldAllowlist = [.. Wanted.Except(["username", "store_location"]), "hostIdentifier", "unixTime"],
    };

    [GeneratedRegex(@"^(openssl|openssl-libs|libssl\d[\d.]*(t64)?)$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex OpenSsl();
    [GeneratedRegex(@"^(openjdk-\d+-(jre|jdk)(-headless)?|java-[\d.]+-openjdk(-headless)?)$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex OpenJdk();
    [GeneratedRegex(@"^temurin-\d+-(jdk|jre)$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Temurin();
    /// <summary>The epoch in front of a Debian version, as in 1:9.2p1-2. It is not part of the product's own version.</summary>
    [GeneratedRegex(@"^\d+:", RegexOptions.CultureInvariant)]
    private static partial Regex Epoch();

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [], (_, _) => null);

    /// <summary>A package under the product's own name, or null when it says nothing about key exchange.</summary>
    private static Software? Package(string name) => name switch
    {
        _ when OpenSsl().IsMatch(name) => new("OpenSSL", "software/openssl"),
        "openssh-server" => new("OpenSSH", "software/openssh"),
        "nginx" => new("nginx", "software/nginx"),
        "apache2" or "httpd" => new("Apache HTTP Server", "software/apache http server"),
        "haproxy" => new("HAProxy", "software/haproxy"),
        "nodejs" => new("Node.js", "software/node.js"),
        _ when OpenJdk().IsMatch(name) => new("OpenJDK", "software/openjdk"),
        _ when Temurin().IsMatch(name) => new("Eclipse Temurin", "software/eclipse temurin"),
        _ => null,
    };

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        // A machine's whole list of packages is one line of the log.
        var cursor = new JsonStreamCursor(source, limits with { MaxLineBytes = Math.Max(limits.MaxLineBytes, 16 * 1024 * 1024) }, severalDocuments: true);
        // The rows of the file are not the records it gives, so the expected number is left to this method.
        var run = new DocumentRun(manifest with { ExpectedRecords = null }, limits, resumeAfterOffset);
        var inventory = new MachineInventory("fingerprint: osquery gives SHA-1 and no SHA-256, so the certificate is recognized by its serial number and end date");
        long rows = 0, known = 0;
        for (var document = 0; await cursor.PeekAsync(cancellationToken).ConfigureAwait(false) is { } first; document++)
        {
            if (first is not ((byte)'[' or (byte)'{')) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file is not osquery output in JSON.");
            var list = first == (byte)'[';
            if (list) await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
            for (var index = 0; ; index++)
            {
                using var item = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                if (item is null) break;
                Cells.RefusePrivateKey(item.RootElement.GetRawText());
                var number = 0;
                foreach (var (row, at, fromList, removed) in Rows(item.RootElement))
                {
                    rows++;
                    var locator = FormattableString.Invariant($"document:{document + 1}/{(list ? "row:" + (index + 1) : "row:" + ++number)}");
                    if (MachineInventory.Take(run, locator, () => { if (Read(inventory, row, at, fromList, removed, locator)) known++; }) is not { } refused) continue;
                    known++;
                    yield return refused;
                }
                if (!list) break;
            }
        }
        if (known == 0)
            throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The file has no rows of the osquery tables os_version, deb_packages, rpm_packages, programs or certificates.");
        if (manifest.ExpectedRecords is { } expected && rows < expected)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file contains fewer rows than its manifest states. The transfer was interrupted.");
        run.Complete(source);
        foreach (var row in MachineInventory.Give(run, inventory.Records())) yield return row;
    }

    /// <summary>The rows of one item: itself, or what a line of the log holds, each with what the line says about the machine and the time.</summary>
    private static IEnumerable<(Cells Row, string? Time, bool FromList, bool Removed)> Rows(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) { yield return (new Cells(), null, true, false); yield break; }
        var isLine = item.TryGetProperty("unixTime", out var unixTime) && (item.TryGetProperty("snapshot", out _) || item.TryGetProperty("columns", out _) || item.TryGetProperty("diffResults", out _));
        if (!isLine) { yield return (Of(item, default), null, true, false); yield break; }
        var time = unixTime.ToString();
        if (item.TryGetProperty("snapshot", out var snapshot) && snapshot.ValueKind == JsonValueKind.Array)
            foreach (var row in snapshot.EnumerateArray()) yield return (Of(row, item), time, true, false);
        if (item.TryGetProperty("columns", out var columns)) yield return (Of(columns, item), time, false, item.TryGetProperty("action", out var action) && action.ToString() == "removed");
        if (!item.TryGetProperty("diffResults", out var changes) || changes.ValueKind != JsonValueKind.Object) yield break;
        // Removed first: an upgrade is one of each, at the same time.
        foreach (var name in new[] { "removed", "added" })
            if (changes.TryGetProperty(name, out var some) && some.ValueKind == JsonValueKind.Array)
                foreach (var row in some.EnumerateArray()) yield return (Of(row, item), time, false, name == "removed");
    }

    private static readonly HashSet<string> Machine = new(StringComparer.OrdinalIgnoreCase) { "hostname", "addresses" };

    private static Cells Of(JsonElement row, JsonElement line)
    {
        var cells = new Cells();
        if (line.ValueKind == JsonValueKind.Object)
        {
            if (line.TryGetProperty("hostIdentifier", out var host)) cells.Add("hostname", host.ToString(), Machine);
            if (line.TryGetProperty("decorations", out var decorations) && decorations.ValueKind == JsonValueKind.Object)
                foreach (var one in decorations.EnumerateObject().Where(d => Machine.Contains(d.Name))) cells.Add(one.Name, one.Value.ToString(), Machine);
            cells.Columns.Clear();
        }
        cells.Add(row, Wanted);
        return cells;
    }

    /// <summary>Which table a row is from: what the query says, or the columns that only one of them has.</summary>
    private static string? Table(Cells row)
    {
        if (row["source_table"] is { } stated) return stated;
        bool Has(string column) => row.Columns.Contains(column);
        if (Has("sha1") && (Has("not_valid_after") || Has("key_algorithm"))) return "certificates";
        if (!Has("name") || !Has("version")) return null;
        if (Has("platform_like") || Has("codename")) return "os_version";
        if (ProgramColumns.Any(Has)) return "programs";
        if (PackageColumns.Any(Has)) return "deb_packages";
        // Many tables have a name and a version. With nothing beside them, only a name that is known counts.
        return row.Columns.IsSubsetOf(Context) ? "programs or packages" : null;
    }

    /// <returns>False for a row of a table that is not read.</returns>
    private static bool Read(MachineInventory inventory, Cells row, string? lineTime, bool fromList, bool removed, string locator)
    {
        var table = Table(row);
        if (table is not ("os_version" or "deb_packages" or "rpm_packages" or "programs" or "programs or packages" or "certificates")) return false;
        var at = Seconds(lineTime ?? row["unix_time"]) ?? throw RowRejectedException.Missing("unix_time");
        var host = row["hostname"];
        inventory.Note(host, at, row, locator, row["addresses"]);
        if (table == "certificates")
        {
            // Authorities come with the system by the hundred, and a certificate in a person's own store is about the person.
            if (removed || row["ca"] == "1" || row["username"] is not null || row["store_location"] is "CurrentUser" or "Users") return true;
            var strength = row["key_strength"];
            inventory.Certificate(host, at, row, locator, row["sha1"],
            [
                ("subjectCommonName", row["common_name"]), ("issuerCommonName", MachineInventory.CommonName(row["issuer2", "issuer"])), ("serialNumber", MachineInventory.Serial(row["serial"])),
                ("notBefore", MachineInventory.Utc(Seconds(row["not_valid_before"]))), ("notAfter", MachineInventory.Utc(Seconds(row["not_valid_after"]))),
                ("keyAlgorithm", row["key_algorithm"]), ("keySize", strength), ("signatureAlgorithm", row["signing_algorithm"]),
            ]);
            return true;
        }
        var name = row["name"] ?? throw RowRejectedException.Missing("name");
        var version = row["version"];
        if (table == "os_version")
        {
            // "22.04.5 LTS (Jammy Jellyfish)": the name in brackets is no part of the version.
            inventory.Install(host, at, row, locator, "os", new Software(name, "os", System: true), version?.Split(" (")[0], fromList, removed);
            return true;
        }
        // dpkg keeps a line for a package that was taken off and left its settings behind.
        if (row["status"] is { } status && !status.EndsWith(" installed", StringComparison.Ordinal)) return true;
        var program = table is "programs" or "programs or packages" ? MachineInventory.Known(name) : null;
        // "Windows 11 Installation Assistant" is a program and not the system.
        var software = table == "programs" ? program is { System: true } ? null : program : Package(name) ?? (program is { System: true } ? null : program);
        inventory.Install(host, at, row, locator, name, software, version is null ? null : Epoch().Replace(version, ""), fromList, removed);
        return true;
    }

    private static DateTimeOffset? Seconds(string? text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and <= SourceTime.MaxUnixMicroseconds / 1_000_000 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
}
