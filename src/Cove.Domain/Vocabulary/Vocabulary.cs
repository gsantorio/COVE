namespace Cove.Domain.Vocabulary;

/// <summary>Independent evidence facts (COVE-Build.md §5). One never promotes into another.</summary>
public static class EvidenceState
{
    public const string Claimed = "claimed";
    public const string Declared = "declared";
    public const string Installed = "installed";
    public const string Configured = "configured";
    public const string Offered = "offered";
    public const string Observed = "observed";
    public const string Tested = "tested";
    public static readonly IReadOnlyList<string> All = [Claimed, Declared, Installed, Configured, Offered, Observed, Tested];
    public static bool IsKnown(string? value) => value is not null && All.Contains(value, StringComparer.Ordinal);
}

/// <summary>Whether the handshake is known to have completed, and who says so.</summary>
public static class HandshakeCompletion
{
    /// <summary>An endpoint provider reported successful completion for this flow.</summary>
    public const string EndpointConfirmed = "endpointConfirmed";
    /// <summary>A negotiation was seen on the wire but no endpoint confirmed completion.</summary>
    public const string Unconfirmed = "unconfirmed";
    /// <summary>An endpoint or alert reported failure.</summary>
    public const string Failed = "failed";
    public const string Unknown = "unknown";
    public static readonly IReadOnlyList<string> All = [EndpointConfirmed, Unconfirmed, Failed, Unknown];
}

public static class PeerVerification
{
    public const string Verified = "verified";
    public const string NotVerified = "notVerified";
    public const string Unknown = "unknown";
    public static readonly IReadOnlyList<string> All = [Verified, NotVerified, Unknown];
}

public static class ObservationMethod
{
    public const string Packet = "packet";
    public const string EndpointReport = "endpointReport";
    public const string Scanner = "scanner";
    public const string Inventory = "inventory";
    public const string Manifest = "manifest";
    public const string Statement = "statement";
    public const string ControlledTest = "controlledTest";
    public static readonly IReadOnlyList<string> All = [Packet, EndpointReport, Scanner, Inventory, Manifest, Statement, ControlledTest];
}

public static class CryptoFunction
{
    public const string KeyEstablishment = "keyEstablishment";
    public const string HandshakeAuthentication = "handshakeAuthentication";
    public const string CertificateSubjectKey = "certificateSubjectKey";
    public const string IssuerSignature = "issuerSignature";
    public const string DataProtection = "dataProtection";
    public const string Hash = "hash";
    public static readonly IReadOnlyList<string> All = [KeyEstablishment, HandshakeAuthentication, CertificateSubjectKey, IssuerSignature, DataProtection, Hash];
    /// <summary>Not a cryptographic function, so it is not in <see cref="All"/>. Scanner inventories and policy rules speak of it by this name.</summary>
    public const string ProtocolVersion = "protocolVersion";
    /// <summary>
    /// What signs sign-in tokens, SAML messages and DNS zones. Not in <see cref="All"/>: no scanner reports it and no rule judges it, and it
    /// never counts for the key exchange of a system.
    /// </summary>
    public const string IdentitySignature = "identitySignature";
    /// <summary>What encrypts sign-in tokens and SAML messages. Apart from <see cref="KeyEstablishment"/>, which is about connections.</summary>
    public const string IdentityEncryption = "identityEncryption";
    /// <summary>The three lists an SSH server sends to every caller. Policy rules name them; an inventory keeps them under the functions above.</summary>
    public const string SshHostKeys = "sshHostKeys", SshCiphers = "sshCiphers", SshMacs = "sshMacs";
}

/// <summary>
/// What a connection's protection comes to, in the five answers every page uses. One function decides it, so two pages
/// cannot count the same connections differently.
/// </summary>
public static class Protection
{
    public const string QuantumSafe = "quantumSafe";
    public const string NotQuantumSafe = "notQuantumSafe";
    /// <summary>An encrypted connection whose key exchange the sensor could not read.</summary>
    public const string Unreadable = "unreadable";
    /// <summary>Application traffic sent with no transport encryption.</summary>
    public const string NotEncrypted = "notEncrypted";
    /// <summary>No encryption handshake to judge, such as a name lookup.</summary>
    public const string None = "none";
    public static readonly IReadOnlyList<string> All = [QuantumSafe, NotQuantumSafe, Unreadable, NotEncrypted, None];

    /// <summary>Protocols a sensor names that carry application data with no transport encryption.</summary>
    public static readonly string[] Unencrypted = ["HTTP", "FTP", "TELNET", "SMTP", "LDAP"];
    /// <summary>Protocols with no cryptographic handshake: they say nothing about key exchange, so no adoption figure counts them.</summary>
    public static readonly string[] Plain = [.. Unencrypted, "DNS", "MDNS", "LLMNR", "NBNS", "NTP", "DHCP", "SSDP"];

    public static string Of(string? classification, string? protocol) => classification switch
    {
        CryptoClass.Hybrid or CryptoClass.PostQuantum => QuantumSafe,
        CryptoClass.Classical => NotQuantumSafe,
        _ when protocol is not null && Unencrypted.Contains(protocol) => NotEncrypted,
        _ when protocol is not null && Plain.Contains(protocol) => None,
        _ => Unreadable,
    };
}

/// <summary>Classification of a single algorithm use. A hybrid classification alone never decides policy acceptance.</summary>
public static class CryptoClass
{
    public const string Classical = "classical";
    public const string Hybrid = "hybrid";
    public const string PostQuantum = "postQuantum";
    public const string Symmetric = "symmetric";
    public const string HashFunction = "hash";
    public const string Unknown = "unknown";
}

public static class ObservedRole
{
    public const string Client = "client";
    public const string Server = "server";
    public const string Unknown = "unknown";
}

public static class CaptureQualityFlag
{
    public const string Truncated = "truncated";
    public const string MetadataUnavailable = "metadataUnavailable";
    public const string PartialNegotiation = "partialNegotiation";
    public const string CaptureLoss = "captureLoss";
    public const string ResumedSession = "resumedSession";
    public const string EncryptedAuthentication = "encryptedAuthentication";
    public const string ProcessBestEffort = "processBestEffort";
}

public static class ImportStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Previewed = "previewed";
    public const string Succeeded = "succeeded";
    public const string Partial = "partial";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public static bool IsTerminal(string s) => s is Succeeded or Partial or Failed or Cancelled;
}

public static class RowOutcomeKind
{
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string Duplicate = "duplicate";
}

public static class MatchStatus
{
    public const string Matched = "matched";
    public const string Unresolved = "unresolved";
    public const string Ambiguous = "ambiguous";
}

public static class Roles
{
    public const string ExecutiveViewer = "executiveViewer";
    public const string Analyst = "analyst";
    public const string ServiceOwner = "serviceOwner";
    public const string DataSteward = "dataSteward";
    public const string Reviewer = "reviewer";
    public const string IntegrationOperator = "integrationOperator";
    public const string PlatformAdministrator = "platformAdministrator";
    public const string Auditor = "auditor";
    /// <summary>First-line support: reads Home, Systems and Certificates, and changes nothing.</summary>
    public const string HelpDesk = "helpDesk";
    public const string Machine = "machine";
    public static readonly IReadOnlyList<string> All = [ExecutiveViewer, Analyst, ServiceOwner, DataSteward, Reviewer, IntegrationOperator, PlatformAdministrator, Auditor, HelpDesk, Machine];
}

/// <summary>Stable, documented error codes returned in Problem Details and row diagnostics.</summary>
public static class ErrorCodes
{
    public const string UnsupportedSchema = "unsupported_schema";
    public const string MalformedDocument = "malformed_document";
    public const string MalformedRow = "malformed_row";
    public const string MissingField = "missing_field";
    public const string InvalidValue = "invalid_value";
    public const string LimitExceeded = "limit_exceeded";
    public const string ProhibitedContent = "prohibited_content";
    public const string SiteMismatch = "site_mismatch";
    public const string EvidenceStateNotPermitted = "evidence_state_not_permitted";
    public const string SourceIdentityChanged = "source_identity_changed";
    public const string InterruptedTransfer = "interrupted_transfer";
    public const string AmbiguousRevision = "ambiguous_revision";
    public const string IdempotencyConflict = "idempotency_conflict";
}

/// <summary>
/// Where a connection was logged by something that is not the client: a sensor on the network, or the server's side of it. The name of the
/// reporting computer then starts with one of these, so that it never matches a computer in inventory, and the client is known by address only.
/// </summary>
public static class LoggedBy
{
    public const string Zeek = "zeek:";
    public const string CloudTrail = "cloudtrail:";
    /// <summary>OpenSSH logs only the clients that did not use a quantum-safe key exchange, so its entries are never part of a share.</summary>
    public const string Sshd = "sshd:";

    public static bool NotTheClient(string computer) =>
        computer.StartsWith(Zeek, StringComparison.OrdinalIgnoreCase) || computer.StartsWith(CloudTrail, StringComparison.OrdinalIgnoreCase) || computer.StartsWith(Sshd, StringComparison.OrdinalIgnoreCase);
}
