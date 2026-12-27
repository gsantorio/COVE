using System.Security.Claims;
using Cove.Data;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Auth;

/// <summary>What the caller may do in the active site. Built server-side from role bindings on every request.</summary>
public sealed class Access
{
    public required string Subject { get; init; }
    public required string DisplayName { get; init; }
    /// <summary>user or machine.</summary>
    public required string Kind { get; init; }
    /// <summary>Whose people and groups the bindings were looked up for: a provider's code, or cove for an account with a password.</summary>
    public required string Provider { get; init; }
    public required IReadOnlyList<string> Groups { get; init; }
    /// <summary>Null for a sample account and for a program.</summary>
    public Account? Account { get; init; }
    public required IReadOnlyList<Site> Sites { get; init; }
    public required Site ActiveSite { get; init; }
    public required IReadOnlyList<string> Roles { get; init; }
    public bool Evidence { get; init; }
    public bool Export { get; init; }
    public bool Approval { get; init; }
    /// <summary>For machine principals: the only source they may act on.</summary>
    public Guid? BoundSourceId { get; init; }

    public bool Has(string permission) => Permissions.Allows(permission, Roles);
}

public static class Permissions
{
    /// <summary>What Home and Systems need: how many addresses are quantum-safe, and which.</summary>
    public const string ReadHome = "home.read";
    public const string ReadCertificates = "certificates.read";
    public const string ReadAggregates = "aggregates.read";
    public const string ReadDetail = "detail.read";
    public const string ReadImports = "imports.read";
    public const string WriteImports = "imports.write";
    public const string ReadConnectors = "connectors.read";
    public const string ReadFindings = "findings.read";
    public const string WriteWork = "work.write";
    public const string RequestException = "exceptions.request";
    public const string WritePolicy = "policy.write";
    public const string Evaluate = "policy.evaluate";
    public const string DecideMatch = "matches.decide";
    public const string WriteScope = "scope.write";
    public const string WriteSnapshots = "snapshots.write";
    public const string WriteConnectors = "connectors.write";
    public const string ReadPlan = "plan.read";
    public const string WritePlan = "plan.write";
    /// <summary>To fetch the two finished reports made for leaders. Requesting any report, and fetching any other, still takes the right to create reports.</summary>
    public const string ReadLeadershipReports = "reports.leadership";
    public const string ReadAudit = "audit.read";
    public const string ReadPeople = "people.read";
    /// <summary>Asked for in addition to <see cref="WriteConnectors"/>. The source and diver routes test the role itself; GovernanceTests keeps the two in step.</summary>
    public const string CreateConnectors = "connectors.create";
    public const string StopAnySchedule = "schedules.stopAny";
    public const string AskAssistant = "assistant.ask";
    /// <summary>Its own permission: a platform administrator reads code reviews and no other single record.</summary>
    public const string ReadCode = "code.read";
    public const string ScanCode = "code.scan";
    /// <summary>One's own review. Only a platform administrator deletes someone else's; the route checks that.</summary>
    public const string DeleteCodeScan = "code.delete";
    /// <summary>Keys with which a pipeline sends code. Whoever holds one uploads without an account.</summary>
    public const string ManageCodeKeys = "code.keys";

    private static readonly Dictionary<string, string[]> Map = new(StringComparer.Ordinal)
    {
        [ReadHome] = [Roles.ExecutiveViewer, Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.IntegrationOperator, Roles.PlatformAdministrator, Roles.Auditor, Roles.HelpDesk],
        [ReadCertificates] = [Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.Auditor, Roles.HelpDesk],
        [ReadAggregates] = [Roles.ExecutiveViewer, Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.IntegrationOperator, Roles.PlatformAdministrator, Roles.Auditor],
        [ReadDetail] = [Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.Auditor],
        [ReadImports] = [Roles.Analyst, Roles.DataSteward, Roles.IntegrationOperator, Roles.PlatformAdministrator, Roles.Auditor, Roles.Machine],
        [WriteImports] = [Roles.IntegrationOperator, Roles.Machine],
        [ReadFindings] = [Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.Auditor],
        [WriteWork] = [Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer],
        [RequestException] = [Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward],
        [WritePolicy] = [Roles.DataSteward, Roles.PlatformAdministrator],
        [Evaluate] = [Roles.Analyst, Roles.DataSteward, Roles.Reviewer],
        [DecideMatch] = [Roles.DataSteward, Roles.Reviewer],
        [WriteScope] = [Roles.Analyst, Roles.DataSteward],
        [WriteSnapshots] = [Roles.Analyst, Roles.DataSteward, Roles.Reviewer, Roles.Auditor],
        [WriteConnectors] = [Roles.IntegrationOperator, Roles.PlatformAdministrator],
        [ReadPlan] = [Roles.ExecutiveViewer, Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.Auditor],
        [ReadLeadershipReports] = [Roles.ExecutiveViewer],
        [WritePlan] = [Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward],
        // Owner's decision, 2026-12-25: connections are an administrator's matter. Whoever may not work on them does not read them either.
        [ReadConnectors] = [Roles.IntegrationOperator, Roles.PlatformAdministrator],
        [ReadAudit] = [Roles.PlatformAdministrator, Roles.Auditor],
        [ReadPeople] = [Roles.PlatformAdministrator, Roles.Auditor],
        [CreateConnectors] = [Roles.PlatformAdministrator],
        [StopAnySchedule] = [Roles.PlatformAdministrator],
        [AskAssistant] = [Roles.ExecutiveViewer, Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.IntegrationOperator, Roles.PlatformAdministrator, Roles.Auditor],
        // Owner's decision, 2026-12-25: administrators see code reviews too, so that they can manage and delete them.
        [ReadCode] = [Roles.Analyst, Roles.ServiceOwner, Roles.DataSteward, Roles.Reviewer, Roles.PlatformAdministrator, Roles.Auditor],
        [ScanCode] = [Roles.Analyst, Roles.ServiceOwner, Roles.IntegrationOperator],
        [DeleteCodeScan] = [Roles.Analyst, Roles.ServiceOwner, Roles.IntegrationOperator, Roles.PlatformAdministrator],
        [ManageCodeKeys] = [Roles.IntegrationOperator, Roles.PlatformAdministrator],
    };

    /// <summary>What each permission lets a person do, in the words shown on the People and roles page and in its order.</summary>
    private static readonly (string Code, string Text)[] Texts =
    [
        (ReadHome, "Open Home and Systems, and see how many servers are quantum-safe"),
        (ReadCertificates, "See certificates, and the alerts about them"),
        (ReadAggregates, "See all figures, services, the inventory and reports made of totals"),
        (ReadConnectors, "See which connections bring information in, and whether they deliver"),
        (AskAssistant, "Ask COVE AI questions about what they can already see"),
        (ReadPlan, "See the plan, goals, milestones, upgrades, budget and how long data stays exposed"),
        (ReadLeadershipReports, "Download finished Executive readiness and Baseline comparison reports without the right to create reports"),
        (ReadDetail, "See single connections, machines and bills of materials"),
        (ReadCode, "See code reviews: what was found, where, and the lines of code kept"),
        (ReadFindings, "See findings, work items, exceptions and rules"),
        (ReadImports, "See deliveries and their refused rows"),
        (WriteWork, "Create work items and move them along"),
        (RequestException, "Ask for an exception to a finding"),
        (WriteScope, "Ask to leave a system out of scope"),
        (DecideMatch, "Decide which system a connection belongs to, and merge duplicate machines"),
        (Evaluate, "Check the evidence against the rules"),
        (WriteSnapshots, "Save a dated snapshot of the figures"),
        (WritePlan, "Change the plan, owners, priorities and budget"),
        (WritePolicy, "Draft policies and obligations, and set certificate alerts"),
        (WriteImports, "Upload files"),
        (ScanCode, "Upload source code for a code review"),
        (DeleteCodeScan, "Delete a code review they uploaded, or any as a platform administrator"),
        (ManageCodeKeys, "Make and revoke the keys a pipeline uses to send code for a review"),
        (WriteConnectors, "Test, run and pause connections, and end a diver's access"),
        (CreateConnectors, "Add connections and divers, change how a connection works, and set up COVE AI"),
        (StopAnySchedule, "Pause or delete report schedules made by someone else"),
        (ReadAudit, "Read the audit trail"),
        (ReadPeople, "See which accounts have which roles"),
    ];

    /// <summary>Every permission with its text and the human roles that hold it. One without a text is listed by its code, never left out.</summary>
    public static IEnumerable<(string Code, string Text, IReadOnlyList<string> Roles)> All =>
        Texts.Concat(Map.Keys.Except(Texts.Select(t => t.Code)).Select(code => (Code: code, Text: code)))
            .Select(t => (t.Code, t.Text, (IReadOnlyList<string>)[.. Map[t.Code].Where(r => r != Domain.Vocabulary.Roles.Machine)]));

    /// <summary>Which roles hold a permission, as a sentence for the person who was refused.</summary>
    public static string Needs(string permission)
    {
        var names = Map[permission].Where(r => r != Roles.Machine)
            .Select(r => string.Concat(r.Select(c => char.IsAsciiLetterUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()))).ToList();
        return $"This needs the role {(names.Count < 2 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} or {names[^1]}")}.";
    }

    public static bool Allows(string permission, IEnumerable<string> roles) => Map.TryGetValue(permission, out var allowed) && roles.Any(allowed.Contains);
}

public sealed class AccessResolver(CoveDbContext db, CoveOptions options, AccountSessions sessions)
{
    public const string SiteHeader = "X-Cove-Site";

    /// <summary>The built-in accounts of the sample installation. Compared without case, as the database does.</summary>
    public static bool IsDemo(string subject) => subject.StartsWith("demo:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Who is asking, before any site: the names that role bindings are looked up by.</summary>
    private sealed record Caller(string Subject, string Kind, string Provider, IReadOnlyList<string> Groups, Account? Account);

    private async Task<Caller?> CallerAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (await sessions.CurrentAsync(user, ct) is { } account) return new(account.Subject, "user", account.Provider, AccountSessions.Groups(account), account);
        var subject = user.FindFirstValue("sub");
        if (string.IsNullOrEmpty(subject)) return null;
        // Sample accounts exist only in the sample installation. Elsewhere a session or a role assignment left over from one opens nothing.
        if (user.Identity?.AuthenticationType == AccountSessions.DemoType) return options.Demo.Accounts && IsDemo(subject) ? new(subject, "user", Account.SettingsProvider, [], null) : null;
        if (user.Identity?.AuthenticationType == AccountSessions.AccountType) return null; // an ended session
        // What is left is a bearer token, from the provider in the settings file or, in the sample installation, from the demo-token command.
        // Such a token cannot speak for an account of COVE's own or of another provider, nor for one that was disabled.
        if (IsDemo(subject) || subject.StartsWith(Account.SubjectPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var machine = user.HasClaim("cove_kind", "machine");
        if (!machine && await db.Accounts.AsNoTracking().AnyAsync(a => a.Subject == subject && (a.Disabled || a.Provider != Account.SettingsProvider), ct)) return null;
        return new(subject, machine ? "machine" : "user", Account.SettingsProvider, machine ? [] : [.. user.FindAll("groups").Select(c => c.Value)], null);
    }

    /// <summary>
    /// Resolves memberships for the principal. The site header only selects among memberships; a site the caller
    /// does not belong to is refused. Returns null when the principal has no binding at all.
    /// </summary>
    public async Task<(Access? Access, bool ForbiddenSite)> ResolveAsync(ClaimsPrincipal user, string? requestedSite, CancellationToken ct)
    {
        if (await CallerAsync(user, ct) is not { } caller) return (null, false);
        var root = caller.Account is { IsRoot: true };
        var bindings = root ? [] : await db.RoleBindingsOfAsync(caller.Kind, caller.Subject, caller.Groups, caller.Provider, ct);
        var siteIds = bindings.Select(b => b.SiteId).Distinct().ToList();
        if (!root && siteIds.Count == 0) return (null, false);
        var sites = await db.Sites.AsNoTracking().Where(s => root || siteIds.Contains(s.Id)).OrderBy(s => s.Code).ToListAsync(ct);
        if (sites.Count == 0) return (null, false);
        Site? active;
        if (string.IsNullOrWhiteSpace(requestedSite)) active = sites[0];
        else
        {
            active = sites.FirstOrDefault(s => string.Equals(s.Code, requestedSite.Trim(), StringComparison.OrdinalIgnoreCase));
            if (active is null) return (null, true);
        }
        var mine = bindings.Where(b => b.SiteId == active.Id).ToList();
        return (new Access
        {
            Subject = caller.Subject,
            DisplayName = caller.Account?.DisplayName ?? user.FindFirstValue("name") ?? mine.Select(b => b.DisplayName).FirstOrDefault(n => n != null) ?? caller.Subject,
            Kind = caller.Kind,
            Provider = caller.Provider,
            Groups = caller.Groups,
            Account = caller.Account,
            Sites = sites,
            ActiveSite = active,
            Roles = root ? [.. SiteWork.HumanRoles.Order(StringComparer.Ordinal)] : [.. mine.Select(b => b.Role).Distinct().OrderBy(r => r, StringComparer.Ordinal)],
            Evidence = root || mine.Any(b => b.EvidenceEntitlement),
            Export = root || mine.Any(b => b.ExportEntitlement),
            Approval = root || mine.Any(b => b.ApprovalEntitlement),
            BoundSourceId = caller.Kind == "machine" ? mine.Select(b => b.SourceInstanceId).FirstOrDefault(s => s != null) : null,
        }, false);
    }
}
