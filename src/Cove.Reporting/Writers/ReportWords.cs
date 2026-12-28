using System.Globalization;
using System.Text.RegularExpressions;

namespace Cove.Reporting.Writers;

/// <summary>
/// Words for people. PDF and XLSX show these; CSV and JSON keep the codes, so a program can rely on them.
/// Only columns that hold codes are translated: a name someone gave a system is never changed.
/// </summary>
internal static partial class ReportWords
{
    private static readonly HashSet<string> CodeColumns = new(StringComparer.Ordinal)
    {
        "status", "currentResult", "purpose", "workStatus", "exceptionStatus", "missingPriorityInputs", "classification", "handshakeCompletion", "peerVerification", "captureQuality", "matchStatus", "capability",
        "resultKind", "state", "keyClassification", "signatureClassification", "origin", "evidenceState", "role", "method", "statementKind", "underlyingResult", "aspect", "code", "lastOutcome", "lastFailure",
        "verification", "stoppedReason", "change", "snapshot", "subjectKind", "type", "response", "linkedBy", "category", "outcome", "missingInputs", "override", "supportCommitment",
    };

    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["keyEstablishment"] = "Key exchange",
        ["handshakeAuthentication"] = "Proof of identity",
        ["certificateSubjectKey"] = "Certificate key",
        ["issuerSignature"] = "Certificate signature",
        ["protocolVersion"] = "TLS version",
        ["dataProtection"] = "Encryption strength",
        ["sshHostKeys"] = "SSH host keys",
        ["sshCiphers"] = "SSH ciphers",
        ["sshMacs"] = "SSH MACs",
        ["postQuantum"] = "Post-quantum",
        ["classical"] = "Not quantum-safe",
        ["neverRun"] = "Never run",
        ["fresh"] = "Up to date",
        ["stale"] = "Out of date",
        ["unseen"] = "No evidence",
        ["cancelled"] = "Canceled",
        ["noResponse"] = "No answer",
        ["pqcOffered"] = "Quantum-safe offered",
        ["pqcNotOffered"] = "Quantum-safe not offered",
        ["negative"] = "Not offered",
        ["insufficientEvidence"] = "Not enough evidence",
        ["conflictingEvidence"] = "Evidence disagrees",
        ["applicabilityPending"] = "Scope not decided",
        ["serverLeaf"] = "Server certificate",
        ["verifiedClosed"] = "Closed and checked",
        ["awaitingVerification"] = "Waiting for a check",
        ["highValue"] = "High-value system",
        ["longLivedSensitivity"] = "Long-lived sensitive data",
        ["deadlineSlack"] = "Time to the deadline",
        ["changeLeadTime"] = "Time a change takes",
        ["protectUntil or protectYears"] = "How long the data must stay secret",
        ["exposedPath"] = "Where the data can be copied",
        ["replacementLeadDays"] = "How long a replacement takes",
        ["fixture"] = "Sample files only",
        ["live"] = "Live product",
        ["unverified"] = "Not checked",
    };

    internal static string Label(string code) => Known.TryGetValue(code, out var words) ? words : Code().IsMatch(code) ? char.ToUpperInvariant(code[0]) + Hump().Replace(code[1..], m => " " + char.ToLowerInvariant(m.Value[0])) : code;

    /// <summary>One cell as a person reads it: words for codes, Yes and No, and times to the minute with the zone.</summary>
    internal static string Cell(object? value, string? column = null) => value switch
    {
        bool b => b ? "Yes" : "No",
        DateTimeOffset t => Time(t),
        decimal amount => amount.ToString("#,0.##", CultureInfo.InvariantCulture),
        string s when column is not null && CodeColumns.Contains(column) => Label(s),
        IEnumerable<string> list when column is not null && CodeColumns.Contains(column) => string.Join("; ", list.Select(Label)),
        // Whole sentences follow each other; short items get a separator.
        IEnumerable<string> list => string.Join("; ", list).Replace(".; ", ". ", StringComparison.Ordinal),
        _ => CellText.Display(value),
    };

    internal static string Time(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>Codes inside a sentence, such as the list of factors behind an ordering.</summary>
    internal static string Sentence(string text) => Inner().Replace(text, m => Label(m.Value) is var words && words.Length > 1 ? char.ToLowerInvariant(words[0]) + words[1..] : m.Value);

    [GeneratedRegex("^[a-z][A-Za-z]*$")] private static partial Regex Code();
    [GeneratedRegex("[A-Z]")] private static partial Regex Hump();
    [GeneratedRegex(@"\b(highValue|longLivedSensitivity|identityDependency|affectedServices|deadlineSlack|changeLeadTime)\b")] private static partial Regex Inner();
}
