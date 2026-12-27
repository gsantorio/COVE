using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Domain.Classification;
using Cove.Domain.Vocabulary;

namespace Cove.Data.Policy;

/// <summary>A refusal with a stable code that the API returns as Problem Details. The message is safe to show.</summary>
public sealed class WorkflowException(string code, int status, string message) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public static WorkflowException NotFound(string what) => new("not_found", 404, what + " was not found in this site.");
    public static WorkflowException Invalid(string code, string message) => new(code, 422, message);
    public static WorkflowException Conflict(string code, string message) => new(code, 409, message);
    public static WorkflowException Forbidden(string code, string message) => new(code, 403, message);
}

public static class AssessmentResult
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string InsufficientEvidence = "insufficientEvidence";
    public const string ConflictingEvidence = "conflictingEvidence";
    public const string NotApplicable = "notApplicable";
    public const string ApplicabilityPending = "applicabilityPending";
}

public static class FindingStatus
{
    public const string Open = "open";
    public const string Assigned = "assigned";
    public const string InProgress = "inProgress";
    public const string AwaitingVerification = "awaitingVerification";
    public const string VerifiedClosed = "verifiedClosed";
    public static readonly IReadOnlyList<string> All = [Open, Assigned, InProgress, AwaitingVerification, VerifiedClosed];
}

/// <summary>
/// Policy rule document, schema <c>cove.policy-rules/1</c> (contracts/schemas/cove.policy-rules-1.schema.json).
/// It is data: rules are matched and counted, never executed.
/// </summary>
public sealed record PolicyRuleSet
{
    public const string SchemaId = "cove.policy-rules/1";
    public string Schema { get; init; } = SchemaId;
    public IReadOnlyList<PolicyRule> Rules { get; init; } = [];
    /// <summary>Published ordering of investigations. Earlier factors win; ties fall through to the next.</summary>
    public IReadOnlyList<string> PriorityOrder { get; init; } = PriorityFactors.Default;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static PolicyRuleSet Parse(string json)
    {
        PolicyRuleSet? set;
        try { set = JsonSerializer.Deserialize<PolicyRuleSet>(json, Json); }
        catch (JsonException) { throw WorkflowException.Invalid("invalid_rules", "The rule document is not valid cove.policy-rules/1 JSON."); }
        if (set is null) throw WorkflowException.Invalid("invalid_rules", "The rule document is empty.");
        var issues = set.Validate();
        if (issues.Count > 0) throw WorkflowException.Invalid("invalid_rules", string.Join(" ", issues));
        return set;
    }

    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        if (Schema != SchemaId) issues.Add("schema must be " + SchemaId + ".");
        if (Rules.Count is 0 or > 200) issues.Add("rules must contain between 1 and 200 rules.");
        foreach (var dup in Rules.GroupBy(r => r.Key, StringComparer.Ordinal).Where(g => g.Count() > 1)) issues.Add($"rule key '{Short(dup.Key)}' is repeated.");
        foreach (var factor in PriorityOrder.Where(f => !PriorityFactors.All.Contains(f))) issues.Add($"priority factor '{Short(factor)}' is not known.");
        foreach (var r in Rules)
        {
            var name = Short(r.Key);
            if (string.IsNullOrWhiteSpace(r.Key) || r.Key.Length > 64 || !r.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) issues.Add("a rule key must be 1-64 letters, digits, '-', '_' or '.'.");
            if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Length > 200) issues.Add($"rule '{name}': title is required (200 characters at most).");
            if (!PolicyPurposes.All.Contains(r.Purpose)) issues.Add($"rule '{name}': purpose must be {string.Join(", ", PolicyPurposes.All.Take(PolicyPurposes.All.Count - 1))} or {PolicyPurposes.All[^1]}.");
            else issues.AddRange(PolicyPurposes.Validate(r).Select(issue => $"rule '{name}': {issue}"));
            if (r.RequiredCompletion is not ("endpointConfirmed" or "any")) issues.Add($"rule '{name}': requiredCompletion must be endpointConfirmed or any.");
            if (r.MinimumSamples is < 1 or > 100000) issues.Add($"rule '{name}': minimumSamples must be between 1 and 100000.");
            if (r.FreshnessHours is < 1 or > 87600) issues.Add($"rule '{name}': freshnessHours must be between 1 and 87600.");
            if (r.Scope.Services is { Count: > 200 } || r.Scope.ClientGroups is { Count: > 200 }) issues.Add($"rule '{name}': scope lists hold 200 entries at most.");
        }
        return issues;
    }

    private static string Short(string? s) => s is null ? "" : s.Length > 40 ? s[..40] : s;
}

public sealed record RuleScope
{
    /// <summary>Service names this rule applies to. Null means every service in the site.</summary>
    public IReadOnlyList<string>? Services { get; init; }
    /// <summary>Client groups that initiate the segment. Null means every segment of the services in scope.</summary>
    public IReadOnlyList<string>? ClientGroups { get; init; }
}

public sealed record PolicyRule
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    /// <summary>Policy family that groups logical rules across profile versions, for example "pq-key-establishment".</summary>
    public string Family { get; init; } = "default";
    /// <summary>One of <see cref="PolicyPurposes.All"/>. Each purpose is judged on its own.</summary>
    public required string Purpose { get; init; }
    public RuleScope Scope { get; init; } = new();
    /// <summary>
    /// Algorithm names accepted for this purpose. Acceptance is by name: being classified hybrid or post-quantum
    /// does not make an algorithm acceptable on its own.
    /// </summary>
    public required IReadOnlyList<string> AcceptedAlgorithms { get; init; }
    /// <summary>certificateSubjectKey and issuerSignature: a certificate still valid after this day must not use a classical algorithm here.</summary>
    public DateOnly? NoClassicalAfter { get; init; }
    /// <summary>protocolVersion: the oldest TLS version the rule allows, such as "TLS 1.3".</summary>
    public string? MinimumVersion { get; init; }
    /// <summary>dataProtection: the smallest strength of the negotiated cipher, in bits: 128, 192 or 256.</summary>
    public int? MinimumStrengthBits { get; init; }
    /// <summary>endpointConfirmed: only endpoint-confirmed completions count toward a pass. any: every observed selection counts.</summary>
    public string RequiredCompletion { get; init; } = "endpointConfirmed";
    /// <summary>Accepted samples needed in the window before the rule can pass.</summary>
    public int MinimumSamples { get; init; } = 1;
    public int? FreshnessHours { get; init; }
    public DateOnly? Deadline { get; init; }
    public int? ChangeLeadDays { get; init; }

    /// <summary>
    /// Accepts a name, code point or OID that the registry says is one of the accepted algorithms, whatever the spelling:
    /// ML-DSA-65, mldsa65 and 0x0905 are one algorithm.
    /// </summary>
    public bool Accepts(string? algorithm) => algorithm is { Length: > 0 } && AcceptedAlgorithms.Any(a => AlgorithmRegistry.IsSameAlgorithm(Purpose, a, algorithm));
}

public static class PriorityFactors
{
    public const string HighValue = "highValue";
    public const string LongLivedSensitivity = "longLivedSensitivity";
    public const string IdentityDependency = "identityDependency";
    public const string AffectedServices = "affectedServices";
    public const string DeadlineSlack = "deadlineSlack";
    public const string ChangeLeadTime = "changeLeadTime";
    public static readonly IReadOnlyList<string> All = [HighValue, LongLivedSensitivity, IdentityDependency, AffectedServices, DeadlineSlack, ChangeLeadTime];
    public static readonly IReadOnlyList<string> Default = All;
}
