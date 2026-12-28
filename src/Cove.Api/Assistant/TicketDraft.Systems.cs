using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Api.Auth;
using Cove.Connectors.Readiness;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;

namespace Cove.Api.Assistant;

/// <param name="System">The system the work was started from, or its machine where that belongs to no system.</param>
/// <param name="IsMachine">`System` names a machine, so it never leaves.</param>
/// <param name="Servers">Every server address of it, with what it takes.</param>
public sealed record SystemTicketSubject(string PublicId, string Title, string Status, DateOnly? Due, bool Overdue, string System, bool IsMachine, string? Owner, IReadOnlyList<EndpointCapabilityDto> Servers);

/// <summary>The ticket for work that started from a system. It says what the Systems page says of that system, from the same answer.</summary>
public sealed partial class TicketDrafts
{
    /// <summary>The work item with the text of its ticket, for a role that may read details, as long as something is left to fix.</summary>
    public async Task<WorkItemDto> WithTicketAsync(Access access, WorkItem row, WorkItemDto item, CancellationToken ct) =>
        await SubjectAsync(access, row, item, ct) is { } subject ? item with { Ticket = new(subject.Title, Text(subject)) } : item;

    /// <summary>What the provider is told about it. Null when the work item has no ticket.</summary>
    public async Task<TicketFacts?> BuildAsync(Access access, WorkItem row, bool shareNames, CancellationToken ct) =>
        await work.WorkItemsAsync(null, null, row.Id, ct) is [var item] && await SubjectAsync(access, row, item, ct) is { } subject ? Facts(subject, shareNames) : null;

    private async Task<SystemTicketSubject?> SubjectAsync(Access access, WorkItem row, WorkItemDto item, CancellationToken ct)
    {
        if (!access.Has(Permissions.ReadDetail) || row.Status == FindingStatus.VerifiedClosed || item.SystemName is null || WorkSubjects.Parse(row.RequestKey) is not { } started) return null;
        var subject = await WorkSubjects.CurrentAsync(db, started, ct);
        var now = clock.GetUtcNow();
        var servers = await takes.AddAsync(await scope.CapabilityAsync(new QueryWindow(null, null, now), ct, p => WorkSubjects.Of(p) == subject), ct);
        if (!servers.Endpoints.Any(Unsafe)) return null;
        var isMachine = servers.Endpoints[0].SystemId is null;
        var owner = isMachine ? null : (await scope.OwnersAsync([subject.Id], now, ct)).GetValueOrDefault(subject.Id)?.Name;
        return new(item.PublicId, item.Title, item.Status, item.DueDate, item.Overdue, item.SystemName, isMachine, owner, servers.Endpoints);
    }

    private static bool Unsafe(EndpointCapabilityDto e) => e.Status is "negative" or "conflicting";

    public static TicketFacts Facts(SystemTicketSubject subject, bool names)
    {
        var words = new StandIns(names);
        var ticket = Written(subject, words);
        var facts = new
        {
            ticket,
            namesWithheld = !names,
            workItem = words.For("WORK", subject.PublicId, always: true),
            system = words.For("SYSTEM", subject.System, always: subject.IsMachine),
            owner = words.For("OWNER", subject.Owner, always: true) ?? NotKnown,
            due = Day(subject.Due) ?? "no due date",
            subject.Overdue,
            progress = Progress(subject.Status),
            serverAddresses = subject.Servers.Take(MaxNamed).Select(e => new
            {
                address = At(e, words),
                result = e.Status switch { "offered" => "quantum-safe", "negative" => "not quantum-safe", "conflicting" => "not known: the tests disagree", _ => "not tested" },
                lastTested = Day(e.LastTestedAt) ?? NotKnown,
                whatItTakes = Unsafe(e) ? Needs(e) : null,
                step = Unsafe(e) ? words.In(e.Takes?.Step) : null,
            }),
        };
        return new TicketFacts(JsonSerializer.Serialize(facts, JsonSerializerOptions.Web), names, words);
    }

    /// <summary>The ticket as a person reads it, with every name.</summary>
    public static string Text(SystemTicketSubject subject)
    {
        var words = new StandIns(shareNames: false);
        return words.Restore(Written(subject, words));
    }

    private static string At(EndpointCapabilityDto e, StandIns words) =>
        words.For("ADDRESS", e.Hostname is { } host ? PolicyEvidence.Address(host, e.Port) : null) ?? string.Create(CultureInfo.InvariantCulture, $"port {e.Port} of {words.For("MACHINE", e.AssetName, always: true)}");

    private static string Needs(EndpointCapabilityDto e) => e.Takes?.Verdict switch
    {
        Takes.SettingOnly => "Only a setting",
        Takes.Upgrade => "An upgrade",
        Takes.Replace => "A replacement",
        _ => "Not known",
    };

    [GeneratedRegex(@"^weak: (?:the server still offers (?<key>.+?), which rest on SHA-1|(?<kind>host key method|cipher|MAC) (?<list>.+)$)", RegexOptions.CultureInvariant)]
    private static partial Regex WeakNote();

    /// <summary>The old methods an SSH server still offers, as Systems says them. Null when its newest test names none. A scan writes "cipher a, b. Why. Also c. Why."</summary>
    private static string? WeakToday(EndpointCapabilityDto e)
    {
        var lists = (e.Evidence.Count > 0 ? e.Evidence[0].Notes : []).Select(n => WeakNote().Match(n)).Where(m => m.Success)
            .Select(m => m.Groups["key"].Success ? (Kind: "key exchange method", Names: m.Groups["key"].Value.Split(", "))
                : (Kind: m.Groups["kind"].Value, Names: [.. m.Groups["list"].Value.Split(". Also ").SelectMany(part => part.Split(". ")[0].Split(", "))])).ToList();
        if (lists.Count == 0) return null;
        var one = lists.Sum(l => l.Names.Length) == 1;
        return $"{string.Join("; ", lists.Select(l => $"{l.Kind}{(l.Names.Length == 1 ? "" : "s")} {string.Join(", ", Few(l.Names))}"))}. Switch {(one ? "it" : "them")} off.";
    }

    private static string Written(SystemTicketSubject subject, StandIns words)
    {
        // Every name first, so that the advice can be cleared of all of them.
        var system = words.For("SYSTEM", subject.System, always: subject.IsMachine);
        var open = subject.Servers.Where(Unsafe).ToList();
        var untested = subject.Servers.Where(e => e.Status == "untested").ToList();
        foreach (var on in open.SelectMany(e => e.Takes?.Basis ?? []))
        {
            words.For("SOFTWARE", on.Found);
            words.For("SOFTWARE", on.Product);
        }
        var machines = subject.Servers.Select(e => e.AssetName).Distinct(StringComparer.OrdinalIgnoreCase).Select(name => words.For("MACHINE", name, always: true)).OfType<string>().ToList();
        var advice = open.GroupBy(e => $"What it takes: {Lower(Needs(e))}. {words.In(e.Takes?.Step) ?? "Find out what it runs."}").ToList();
        // One answer for all of them is said once.
        var todo = advice.Count == 1 ? [advice[0].Key] : advice.Take(MaxNamed).Select(g => $"- {string.Join(", ", Few([.. g.Select(e => At(e, words))]))}. {g.Key}").ToArray();
        var (disagree, without) = (open.Count(e => e.Status == "conflicting"), open.Count(e => e.Status == "negative"));
        var weak = subject.Servers.Select(e => (At: e, Weak: WeakToday(e))).Where(w => w.Weak is not null).ToList();
        string List(IEnumerable<EndpointCapabilityDto> of) => string.Join(", ", Few([.. of.Select(e => At(e, words))]));

        string[] lines =
        [
            "What is wrong",
            without == 0 ? "The newest scans disagree about quantum-safe key exchange."
                : (open.Count == 1 ? "The server does" : without == 1 ? "1 server address does" : $"{without} server addresses do") + " not use quantum-safe key exchange."
                    + (disagree == 0 ? "" : $" The newest scans disagree about {disagree} more."),
            $"Last checked: {Day(open.Max(e => e.LastTestedAt)) ?? NotKnown}.",
            $"Work item {words.For("WORK", subject.PublicId, always: true)}.",
            "",
            "Why it matters",
            Why(CryptoFunction.KeyEstablishment),
            "",
            "Where",
            $"System: {system}",
            $"{(open.Count == 1 ? "Server address" : "Server addresses")}: {List(open)}",
            .. untested.Count == 0 ? [] : new[] { $"Not tested yet: {List(untested)}" },
            $"{(machines.Count == 1 ? "Machine" : "Machines")}: {string.Join(", ", Few(machines))}",
            $"Owner: {words.For("OWNER", subject.Owner, always: true) ?? "none on record"}",
            "",
            "What to do",
            .. todo,
            .. Few([.. weak.Select(w => $"Weak today on {At(w.At, words)}: {words.In(w.Weak)}")]),
            subject.Due is { } due ? $"Finish by {Day(due)}.{(subject.Overdue ? " That date has passed." : "")}" : "No due date is set.",
            "If it goes wrong: put back the version and the settings from before the change.",
            "",
            "How to check it is fixed",
            $"Scan again after the change. The scan has to find every address of {system} quantum-safe.",
        ];
        return string.Join('\n', lines);

        static string Lower(string text) => char.ToLowerInvariant(text[0]) + text[1..];
    }
}
