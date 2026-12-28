using System.Globalization;
using System.Security.Cryptography;
using Cove.Connectors.Readiness;
using Cove.Data.Queries;
using Cove.Domain.Vocabulary;

namespace Cove.Reporting;

public sealed record FederalInventoryData(IReadOnlyList<SystemProfile> Systems, VulnerableUses Vulnerable, IReadOnlyList<ModuleValidationDto> Modules, IReadOnlyList<ServiceAgilityDto> Services);
public sealed record ProtocolRegisterData(IReadOnlyList<SystemProfile> Systems, ProtocolRegister Register);
public sealed record CertificateRegisterData(IReadOnlyList<SystemProfile> Systems, CertificateRegister Register);

/// <summary>
/// Lists in the shape an auditor or a regulator asks for. Each fills what the evidence and the owners state, leaves the rest empty and counts
/// it at the top. What the documents ask for was read at the address named in the report, on <see cref="ReadOn"/>.
/// </summary>
public static class AuditRegisters
{
    internal const string ReadOn = "2026-12-27";
    internal const string InventoryMemo = "https://www.whitehouse.gov/wp-content/uploads/2022/11/M-23-02-M-Memo-on-Migrating-to-Post-Quantum-Cryptography.pdf";
    internal const string PlanMemo = "https://www.whitehouse.gov/wp-content/uploads/2026/06/M-26-15-Execution-of-the-Migration-to-Post-Quantum-Cryptography.pdf";
    private const string PciStatement = "https://blog.pcisecuritystandards.org/pci-ssc-issues-statement-on-acceptable-cryptography";
    private const string DoraStandard = "https://eur-lex.europa.eu/legal-content/EN/TXT/HTML/?uri=OJ:L_202401774";
    private const string Template = "owner template designation, column ";
    /// <summary>M-23-02 asks for data that is still mission-sensitive in 2035.</summary>
    private static readonly DateOnly Sensitive = new(2035, 1, 1);

    private static ReportMetric Missing(string key, string item, int missing, int of, string things, string? where = null) =>
        new(key, item, Rate.Of(missing, of), string.Create(CultureInfo.InvariantCulture, $"Missing for {missing} of {of} {things}{(where is null || missing == 0 ? "" : ". Record it in: " + where)}"));

    internal static TableSection Table(string key, string title, string? note, ReportColumn[] columns, IEnumerable<object?[]> rows)
    {
        var list = rows.ToList();
        return new(key, title, note, columns, list, list.Count);
    }

    internal static bool IsHighValue(SystemProfile s) => s.HighValue == "true";
    internal static bool IsHighImpact(SystemProfile s) => s.Said("fips199") == "high";

    // ---------- Federal inventory (OMB M-23-02) ----------

    public static IReadOnlyList<ReportSection> FederalInventory(FederalInventoryData d)
    {
        var own = d.Systems.Where(s => !s.Outside).ToList();
        // A reference that says nothing about the system: the memo asks that no name reveals what a system does or where it is.
        var numbered = own.Select(s => (System: s, Ref: Reference(s.Id))).ToList();
        var uses = d.Vulnerable.Uses.ToLookup(u => u.ServiceId);
        var unjudged = d.Vulnerable.Unjudged.ToLookup(u => u.ServiceId);
        var rows = numbered.OrderBy(n => Scope(n.System) switch { NotKnown => 1, NotOnThese => 2, _ => 0 })
            .SelectMany(n => (n.System.ServiceId is { } id ? uses[id] : []).Select(u => (n.Ref, n.System, Use: u))).ToList();
        var highValue = own.Where(IsHighValue).ToList();
        var cloud = own.Where(s => s.Said("hosting") is { } h && h != "agency").ToList();
        int None(string attribute) => own.Count(s => s.Said(attribute) is null);
        return
        [
            new MetricSection("missing", "What is missing", "Empty cells in the inventory, counted.",
            [
                Missing("fismaId", "FISMA system ID", None("fismaId"), own.Count, "systems", Template + "fismaId"),
                Missing("fips199", "FIPS 199 category", None("fips199"), own.Count, "systems", Template + "fips199"),
                Missing("highValue", "Whether it is a high value asset", own.Count(s => s.HighValue is null), own.Count, "systems", Template + "highValue"),
                Missing("hvaId", "High value asset ID", highValue.Count(s => s.Said("hvaId") is null), highValue.Count, "high value assets", Template + "hvaId"),
                Missing("evidence", "Evidence of the cryptography in use", own.Count(s => s.ServiceId is not { } id || !d.Vulnerable.WithEvidence.Contains(id)), own.Count, "systems", "a traffic or scan connection"),
                Missing("keyBits", "Key length", rows.Count(r => r.Use.KeyBits is null), rows.Count, "rows"),
                Missing("softwareType", "Kind of software package", None("softwareType"), own.Count, "systems", Template + "softwareType"),
                Missing("softwareVendor", "Vendor or developer", None("softwareVendor"), own.Count, "systems", Template + "softwareVendor"),
                Missing("operatingSystems", "Operating system", own.Count(s => s.OperatingSystems.Count == 0), own.Count, "systems", "the inventory connection"),
                Missing("hosting", "Hosting", None("hosting"), own.Count, "systems", Template + "hosting"),
                Missing("cloudProvider", "Cloud provider", cloud.Count(s => s.Said("cloudProvider") is null), cloud.Count, "systems hosted in a cloud", Template + "cloudProvider"),
                Missing("dataTypes", "Types of data", None("dataTypes"), own.Count, "systems", Template + "dataTypes"),
                Missing("protectUntil", "How long the data needs protection", own.Count(s => s.ProtectUntil is null), own.Count, "systems", "owner template dataLifetime"),
            ]),
            Table("inventory", "Inventory", $"One row for each system and quantum-vulnerable algorithm that connections used or scans found on offer in the period, in the order of OMB M-23-02, section II.A ({InventoryMemo}, read {ReadOn}). "
                    + "The memo asks for identifiers only, so this table holds no system name and no address. The reference is made from the ID of the system's record in the inventory, so it is the same in every report. Algorithms known only from code or a supplier's list are left out: that does not show use. Systems the memo asks for come first.",
                [new("systemRef", "Reference", 0.7), new("fismaId", "FISMA system ID", 1.1), new("fips199", "FIPS 199 category", 0.9), new("highValue", "High value asset", 0.8), new("hvaId", "HVA ID", 0.9), new("memoScope", "Asked for because", 1.6),
                    new("algorithm", "Algorithm", 1.5), new("service", "Service provided", 1.8), new("keyBits", "Key length (bits)", 0.8), new("evidence", "Known from", 1.2), new("softwareType", "Software package", 0.9), new("softwareVendor", "Vendor or developer", 1.3),
                    new("operatingSystems", "Operating systems", 1.6), new("hosting", "Hosted by", 1.1), new("cloudProvider", "Cloud provider", 1.1), new("dataTypes", "Types of data", 1.3), new("protectUntil", "Protect the data until", 1), new("notes", "Notes", 1)],
                rows.Select(r => new object?[] { r.Ref, r.System.Said("fismaId"), Category(r.System.Said("fips199")), YesNo(r.System.HighValue), r.System.Said("hvaId"), Scope(r.System), r.Use.Algorithm, Provides(r.Use.Function), r.Use.KeyBits,
                    r.Use.EvidenceStates.Select(Known).ToList(), Package(r.System.Said("softwareType")), r.System.Said("softwareVendor"), r.System.OperatingSystems, Hosted(r.System.Said("hosting")), r.System.Said("cloudProvider"), r.System.Said("dataTypes"), r.System.ProtectUntil, null })),
            Table("systems", "Which system is which", "For your own use. Do not submit this table: it holds names.",
                [new("systemRef", "Reference", 0.7), new("system", "System", 2), new("rows", "Rows", 0.6), new("why", "Why no row", 3), new("missing", "Missing", 3)],
                numbered.Select(n =>
                {
                    var count = n.System.ServiceId is { } id ? uses[id].Count() : 0;
                    var why = count > 0 ? null : n.System.ServiceId is not { } known ? "The inventory lists no service for it, so no evidence can be tied to it."
                        : !d.Vulnerable.WithEvidence.Contains(known) ? "No connection or scan shows its cryptography in this period."
                        : unjudged.Contains(known) ? "Its algorithms could not be judged. See the next table." : "No quantum-vulnerable algorithm was seen.";
                    return new object?[] { n.Ref, n.System.Name, count, why, MissingItems(n.System) };
                })),
            .. Validations(d, numbered),
            Table("notJudged", "Could not be judged", "For your own use. Do not submit this table: it holds names. Public-key uses whose algorithm is not known or not reported. The memo encourages agencies to include any algorithm not known to resist a quantum computer.",
                [new("systemRef", "Reference", 0.7), new("system", "System", 1.6), new("service", "Service provided", 1.8), new("name", "Reported as", 1.6), new("reason", "Reason", 3), new("where", "Where", 1.8)],
                numbered.Where(n => n.System.ServiceId is not null).SelectMany(n => unjudged[n.System.ServiceId!.Value].Select(u => new object?[] { n.Ref, n.System.Name, Provides(u.Function), u.Name, u.Reason, u.Where }))),
        ];
    }

    /// <summary>Validated cryptographic modules. The memo does not ask for them; the people who read an inventory do.</summary>
    private static IEnumerable<ReportSection> Validations(FederalInventoryData d, IReadOnlyList<(SystemProfile System, string Ref)> numbered)
    {
        var run = d.Services.ToDictionary(s => s.ServiceId, s => s.Modules);
        IReadOnlyList<ModuleValidationDto> Of(SystemProfile s) => s.ServiceId is { } id ? run.GetValueOrDefault(id) ?? [] : [];
        int Count(string verdict) => d.Modules.Count(m => m.Verdict == verdict);
        yield return new MetricSection("moduleCounts", "Validated cryptographic modules", $"Not part of what the memo asks for. From the owner template moduleValidation, by the rules of NIST's program ({ModuleValidation.Program}, read {ModuleValidation.ReadOn}). Nobody compared the records with NIST's list.",
        [
            new("modules", "Modules on record", d.Modules.Count),
            new("modulesActive", "Recorded as active under FIPS 140-3", Count(ModuleVerdict.Active)),
            new("modulesPostQuantum", "Of these, the certificate lists ML-KEM, ML-DSA or SLH-DSA", d.Modules.Count(m => m is { Verdict: ModuleVerdict.Active, PostQuantum.Count: > 0 })),
            new("modulesHistorical", "Historical: existing systems only", Count(ModuleVerdict.Historical)),
            new("modulesRevoked", "Revoked", Count(ModuleVerdict.Revoked)),
            new("modulesNotKnown", "Could not be judged", Count(ModuleVerdict.NotKnown)),
            new("systemsWithoutModule", "Systems with no module on record", numbered.Count(n => Of(n.System).Count == 0)),
        ]);
        yield return Table("modules", "Modules and their validation", "For your own use. Do not submit this table: it names products. A system is listed where its machines run the exact release on record.",
            [new("product", "Product", 1.6), new("release", "Release", 1), new("certificate", "Certificate", 1), new("standard", "Standard", 0.9), new("status", "Status on record", 0.9), new("verdict", "Judged", 1.1), new("reason", "Reason", 3), new("postQuantum", "Post-quantum algorithms listed", 1.6), new("checkedOn", "Looked up on", 0.9), new("systems", "Run by", 1.4)],
            d.Modules.Select(m => new object?[] { m.Product, m.Release, m.Certificate, m.Standard, m.StatusOnRecord, Judged(m.Verdict), m.Reason, m.PostQuantum switch { null => "Not on record", { Count: 0 } => "None", { } names => string.Join(", ", names) }, m.CheckedOn,
                numbered.Where(n => Of(n.System).Any(x => x.Id == m.Id && x.Installed.Contains(m.Release ?? "", StringComparer.OrdinalIgnoreCase))).Select(n => n.Ref).ToList() }));
    }

    private static string Judged(string verdict) => verdict switch { ModuleVerdict.Active => "Active", ModuleVerdict.Historical => "Historical", ModuleVerdict.Revoked => "Revoked", _ => "Could not be judged" };

    /// <summary>A short form of the ID that does not change when systems come and go. Not its first characters: those are a time, and the same for all systems of one import.</summary>
    private static string Reference(Guid id) => "S-" + Convert.ToHexString(SHA256.HashData(id.ToByteArray(bigEndian: true)))[..10];

    private const string NotKnown = "Not known", NotOnThese = "None of these grounds";

    /// <summary>The grounds of section II.A the evidence can show. An agency can name others.</summary>
    private static string Scope(SystemProfile s)
    {
        List<string> grounds = [];
        if (IsHighImpact(s)) grounds.Add("High impact");
        if (IsHighValue(s)) grounds.Add("High value asset");
        if (s.ProtectUntil >= Sensitive) grounds.Add("Data still sensitive in 2035");
        return grounds.Count > 0 ? string.Join("; ", grounds) : s.Said("fips199") is null || s.HighValue is null || s.ProtectUntil is null ? NotKnown : NotOnThese;
    }

    private static List<string> MissingItems(SystemProfile s)
    {
        (string Item, bool Absent)[] items =
        [
            ("FISMA system ID", s.Said("fismaId") is null), ("FIPS 199 category", s.Said("fips199") is null), ("high value asset or not", s.HighValue is null), ("high value asset ID", IsHighValue(s) && s.Said("hvaId") is null),
            ("software package", s.Said("softwareType") is null), ("vendor", s.Said("softwareVendor") is null), ("operating system", s.OperatingSystems.Count == 0), ("hosting", s.Said("hosting") is null),
            ("cloud provider", s.Said("hosting") is { } h && h != "agency" && s.Said("cloudProvider") is null), ("types of data", s.Said("dataTypes") is null), ("how long the data needs protection", s.ProtectUntil is null),
        ];
        return [.. items.Where(i => i.Absent).Select(i => i.Item)];
    }

    /// <summary>The words of the memo for the three services a cryptographic system can provide.</summary>
    private static string Provides(string function) => function == CryptoFunction.KeyEstablishment ? "Creation and exchange of encryption keys"
        : function == CryptoFunction.IssuerSignature ? "Digital signatures (certificate signature)" : function == CryptoFunction.CertificateSubjectKey ? "Digital signatures (certificate key)" : "Digital signatures (proof of identity)";
    internal static string? Category(string? code) => code is null ? null : char.ToUpperInvariant(code[0]) + code[1..];
    internal static string? YesNo(string? code) => code switch { "true" => "Yes", "false" => "No", _ => null };
    private static string? Package(string? code) => code switch { "cots" => "COTS", "gots" => "GOTS", "other" => "Other", _ => null };
    private static string? Hosted(string? code) => code switch { "agency" => "The agency", "commercialCloud" => "Commercial cloud", "governmentCloud" => "Government cloud", "hybrid" => "Hybrid", _ => null };
    private static string Known(string state) => state switch { EvidenceState.Observed => "Seen in connections", EvidenceState.Offered => "Found on offer by a scan", _ => Category(state)! };

    // ---------- Protocols and cipher suites (PCI DSS 12.3.3) ----------

    /// <summary>Why this table can differ from the share of quantum-safe connections of the same period.</summary>
    internal const string JudgedToday = "Key exchange is judged here with the current list of methods. Home and Systems keep the verdict of the day a connection arrived, so for older connections the two can differ.";

    public static IReadOnlyList<ReportSection> Protocols(ProtocolRegisterData d)
    {
        var systems = d.Systems.Where(s => s.ServiceId is not null).ToDictionary(s => s.ServiceId!.Value);
        SystemProfile? Of(Guid? id) => id is { } known ? systems.GetValueOrDefault(known) : null;
        // The path step says what the connection is for, the mission what the system is for.
        string? Purpose(Guid? id, string? step) => (step, Of(id)?.Said("mission")) switch { (null, var m) => m, ({ } s, null) => s, ({ } s, { } m) => $"{m} ({s})" };
        var used = d.Register.Used.OrderBy(u => Of(u.ServiceId)?.Name is null).ThenBy(u => Of(u.ServiceId)?.Name, StringComparer.Ordinal).ThenBy(u => u.Where, StringComparer.Ordinal).ThenBy(u => u.Protocol, StringComparer.Ordinal).ThenBy(u => u.Version, StringComparer.Ordinal)
            .ThenBy(u => u.CipherSuite, StringComparer.Ordinal).ThenBy(u => u.KeyExchange, StringComparer.Ordinal).ThenBy(u => u.PathStep, StringComparer.Ordinal).ThenBy(u => u.ServiceId).ToList();
        ReportMetric No(string key, string item, Func<ProtocolUse, bool> absent, string? where = null) => Missing(key, item, used.Count(absent), used.Count, "rows", where);
        return
        [
            new MetricSection("missing", "What is missing", "Empty cells in the register of what is in use, counted.",
            [
                No("system", "System", u => Of(u.ServiceId) is null, "Unmatched connections"), No("purpose", "Purpose", u => Purpose(u.ServiceId, u.PathStep) is null, Template + "mission"), No("protocol", "Protocol", u => u.Protocol is null),
                No("version", "Protocol version", u => u.Version is null), No("cipherSuite", "Cipher suite", u => u.CipherSuite is null), No("keyExchange", "Key exchange", u => u.KeyExchange is null),
            ]),
            Table("inUse", "In use", $"What connections used in the period, one row for each combination, place and purpose. Prepared for the inventory in PCI DSS requirement 12.3.3. The columns follow a public page of the PCI Security Standards Council ({PciStatement}, read December 27, 2026). The standard itself was not read. By that page, the requirement also asks for active monitoring and a response plan, which this file does not replace. {JudgedToday}",
                [new("system", "System", 1.4), new("purpose", "Purpose", 2), new("protocol", "Protocol", 0.8), new("version", "Version", 0.8), new("cipherSuite", "Cipher suite", 2.2), new("keyExchange", "Key exchange", 1.4), new("where", "Where", 1.8), new("quantumSafe", "Quantum-safe key exchange", 1), new("weakness", "Weak today", 2),
                    new("connections", "Connections", 0.8), new("firstSeen", "First seen", 1.3), new("lastSeen", "Last seen", 1.3)],
                used.Select(u => new object?[] { Of(u.ServiceId)?.Name, Purpose(u.ServiceId, u.PathStep), u.Protocol, u.Version, u.CipherSuite, u.KeyExchange, u.Where, Verdict(u.QuantumSafe), u.Weakness, u.Connections, u.FirstSeen, u.LastSeen })),
            Table("offered", "On offer", "What scans found on offer. Something on offer can be used, but no connection here shows that it was.",
                [new("system", "System", 1.4), new("purpose", "Purpose", 2), new("purposeKind", "Kind", 1), new("name", "Name", 2.2), new("where", "Where", 1.8), new("quantumSafe", "Quantum-safe key exchange", 1), new("weakness", "Weak today", 2), new("lastSeen", "Last seen", 1.3)],
                d.Register.Offered.OrderBy(o => Of(o.ServiceId)?.Name is null).ThenBy(o => Of(o.ServiceId)?.Name, StringComparer.Ordinal).Select(o => new object?[] { Of(o.ServiceId)?.Name, Purpose(o.ServiceId, null), Kind(o.Kind), o.Name, o.Where,
                    o.Kind == CryptoFunction.KeyEstablishment ? Verdict(o.QuantumSafe) : null, o.Weakness, o.LastSeen })),
        ];
    }

    private static string Verdict(bool? safe) => safe switch { true => "Yes", false => "No", null => "Could not judge" };
    private static string Kind(string function) => function switch { CryptoFunction.ProtocolVersion => "Protocol version", CryptoFunction.KeyEstablishment => "Key exchange", CryptoFunction.DataProtection => "Cipher", CryptoFunction.Hash => "Hash", _ => "Signature" };

    // ---------- Certificates and devices (DORA) ----------

    public static IReadOnlyList<ReportSection> Certificates(CertificateRegisterData d)
    {
        var systems = d.Systems.Where(s => s.ServiceId is not null).ToDictionary(s => s.ServiceId!.Value);
        SystemProfile? Of(Guid? id) => id is { } known ? systems.GetValueOrDefault(known) : null;
        var own = d.Systems.Where(s => !s.Outside).ToList();
        string Critical(SystemProfile? s) => YesNo(s?.Said("criticalFunction")) ?? "Not stated";
        static int Order(string critical) => critical switch { "Yes" => 0, "Not stated" => 1, _ => 2 };
        // The certificate of someone else's server is not on a device of this site.
        var rows = d.Register.Holders.Where(h => Of(h.ServiceId) is not { Outside: true }).Select(h => (Holder: h, System: Of(h.ServiceId), Critical: Critical(Of(h.ServiceId))))
            .OrderBy(r => Order(r.Critical)).ThenBy(r => r.System?.Name is null).ThenBy(r => r.System?.Name, StringComparer.Ordinal).ToList();
        var outside = d.Register.Holders.Where(h => Of(h.ServiceId) is { Outside: true }).Select(h => h.Sha256).Except(rows.Select(r => r.Holder.Sha256)).Count();
        ReportMetric No(string key, string item, Func<CertificateHolder, bool> absent, string? where = null) => Missing(key, item, rows.Count(r => absent(r.Holder)), rows.Count, "rows", where);
        return
        [
            new MetricSection("missing", "What is missing", "Empty cells in the register, counted.",
            [
                Missing("criticalFunction", "Whether it supports a critical or important function", own.Count(s => s.Said("criticalFunction") is null), own.Count, "systems", Template + "criticalFunction"),
                No("system", "System", h => Of(h.ServiceId) is null), No("device", "Device", h => h.Device is null, "the inventory connection"), No("validTo", "End date", h => h.NotAfter is null), No("keyAlgorithm", "Key algorithm", h => h.KeyAlgorithm is null),
                new("outside", "Certificates seen only on outside services, left out", outside),
            ]),
            Table("certificates", "Certificates and devices", $"One row for each certificate, device and system. Systems that support a critical or important function come first. Prepared for Article 7(4) of Delegated Regulation (EU) 2024/1774 ({DoraStandard}, read {ReadOn}). "
                    + "A device is named when it presented the certificate, or when an authority's export declares the certificate for it. The column Known from says which. Key stores and hardware modules that present nothing do not appear.",
                [new("criticalFunction", "Critical or important function", 1), new("system", "System", 1.4), new("subject", "Certificate", 1.8), new("issuer", "Issuer", 1.6), new("serialNumber", "Serial number", 1.4), new("sha256", "SHA-256 fingerprint", 2.6), new("role", "Role", 1), new("device", "Device", 1.4),
                    new("address", "Address", 1.8), new("evidence", "Known from", 1.4), new("keyAlgorithm", "Key algorithm", 1), new("keyBits", "Key length (bits)", 0.8), new("signatureAlgorithm", "Signature", 1.4), new("validFrom", "Valid from", 1.2), new("validTo", "Valid to", 1.2), new("lastSeen", "Last seen", 1.2)],
                rows.Select(r => new object?[] { r.Critical, r.System?.Name, r.Holder.Subject, r.Holder.Issuer, r.Holder.SerialNumber, r.Holder.Sha256, r.Holder.Role, r.Holder.Device, r.Holder.Address, r.Holder.Declared switch { true => "Declared, not seen in use", false => "Seen in use", null => null }, r.Holder.KeyAlgorithm, r.Holder.KeyBits, r.Holder.SignatureAlgorithm,
                    r.Holder.NotBefore, r.Holder.NotAfter, r.Holder.Declared == true ? null : r.Holder.LastSeen })),
            Table("addressesWithoutCertificate", "Server addresses with no certificate known", "The register has nothing to say about these. Scan them, or import their certificates.",
                [new("criticalFunction", "Critical or important function", 1), new("system", "System", 1.6), new("address", "Address", 2), new("device", "Device", 1.6)],
                d.Register.Addresses.Where(a => Of(a.ServiceId) is { Outside: false }).Select(a => (Address: a, System: Of(a.ServiceId)!)).OrderBy(a => Order(Critical(a.System))).ThenBy(a => a.System.Name, StringComparer.Ordinal)
                    .Select(a => new object?[] { Critical(a.System), a.System.Name, a.Address.Address, a.Address.Device })),
        ];
    }
}
