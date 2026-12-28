using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Api.Auth;
using Cove.Connectors.CodeScan;
using Cove.Connectors.CycloneDx;
using Cove.Data;
using Cove.Data.Certificates;
using Cove.Data.Planning;
using Cove.Data.Policy;
using Cove.Data.Queries;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Verdicts = Cove.Connectors.Readiness.Takes;

namespace Cove.Api.Assistant;

/// <param name="Json">What the provider is told about the site.</param>
/// <param name="LeftOut">Named rows that did not fit.</param>
public sealed record AssistantFacts(string Json, bool Names, int LeftOut);

/// <summary>
/// Builds what COVE AI's provider is told about the site, from the same queries the pages use, so the two cannot
/// disagree. Each part needs the permission its page needs, so the provider never gets more than the asker could read.
/// Names go only when the administrator shares them and the asker may read details. Left out on purpose, whatever the settings:
/// people, their accounts and addresses, and who uploaded, asked for or decided something; titles, goal names, notes and reasons that
/// people typed (they can name people); program names (their paths can hold an account name); names of connections and divers; from a
/// code review its files, paths, lines, repository, branch and libraries, and every algorithm name the registry does not have (it is
/// text from somebody's code); keys, tokens and pipeline keys; the audit trail; how people sign in; addresses of evidence, and evidence.
/// </summary>
public sealed class AssistantContext(ReadQueries read, ScopeQueries scope, InventoryQueries inventory, WorkQueries work, PlanningQueries planning, WorkflowService workflow, CoveDbContext db, TimeProvider clock,
    CodeScanQueries code, CodeSummaryQueries codeSummary, CbomQueries cboms, GoalQueries goals, AlertQueries alerts, CapabilityHistory history, ChangeQueries changes, WhatItTakesQueries takes)
{
    public const int MaxLength = 20_000;
    private const int MaxRows = 40;

    public async Task<AssistantFacts> BuildAsync(Access access, bool shareNames, QueryWindow w, CancellationToken ct)
    {
        var detail = access.Has(Permissions.ReadDetail);
        var names = shareNames && detail;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var counts = new Dictionary<string, object> { ["period"] = new { w.From, w.To, w.AsOf } };
        // In order of importance: when room runs out, every list is shortened from its end.
        var rows = new Dictionary<string, IReadOnlyList<object>>();
        // So an answer can say that a role does not include something, rather than that there is none of it.
        (string Permission, string Part)[] parts = [(Permissions.ReadDetail, "traffic, certificates, suppliers, lifecycle and exposure"), (Permissions.ReadCode, "code reviews"), (Permissions.ReadFindings, "findings, work items, exceptions and rules"),
            (Permissions.ReadPlan, "the plan and its goals"), (Permissions.ReadConnectors, "connections and divers")];
        var closed = parts.Where(p => !access.Has(p.Permission)).Select(p => p.Part).ToList();
        // A CBOM page shows what either right opens: all of them with the first, those from code with the second.
        if (!detail) closed.Add(access.Has(Permissions.ReadCode) ? "CBOMs from suppliers and of systems (only those made from code are included)" : "CBOMs");
        if (closed.Count > 0) counts["notIncludedInThisPersonsRole"] = closed;

        if (access.Has(Permissions.ReadAggregates))
        {
            var capability = await takes.AddAsync(await scope.CapabilityAsync(w, ct), ct);
            counts["serversTestedForQuantumSafeKeyExchange"] = new
            {
                quantumSafe = capability.Offered,
                notQuantumSafe = capability.Negative,
                testsDisagree = capability.Conflicting,
                notTested = capability.Untested,
                capability.Total,
                meaning = capability.Definition,
            };
            int Takes(string verdict) => capability.Endpoints.Count(e => e.Takes?.Verdict == verdict);
            counts["whatTheServersThatAreNotQuantumSafeNeed"] = new
            {
                onlyASetting = Takes(Verdicts.SettingOnly),
                anUpgrade = Takes(Verdicts.Upgrade),
                aReplacement = Takes(Verdicts.Replace),
                notKnown = Takes(Verdicts.NotKnown),
                meaning = $"What the versions on record could do by a catalog of {capability.CatalogReadOn:yyyy-MM-dd}, not what a test found. Servers whose tests disagree are included. Not known is never nothing to do.",
            };
            // A second fact, never mixed into the figure above.
            var proof = ServerAuthenticationDto.Behind(capability.Endpoints);
            counts["certificatesOfServersThatAcceptQuantumSafeKeyExchange"] = new
            {
                servers = proof.All,
                certificateNotQuantumSafe = proof.NotQuantumSafe,
                certificateNotKnown = proof.NotKnown,
                meaning = "Key exchange keeps traffic secret; the certificate proves who the server is. Key exchange comes first, because traffic recorded today can be decrypted later. Certificates follow when certificate authorities issue quantum-safe ones. SSH servers are not in these figures.",
            };
            var coverage = await scope.CoverageAsync(w, ct);
            counts["systemsWatched"] = new { fully = coverage.Full, partly = coverage.Partial, onlyOldEvidence = coverage.Stale, notSeen = coverage.Unseen, inScope = coverage.Eligible, coverage.Excluded, meaning = coverage.Definition };
            var readiness = await read.ReadinessAsync(w, ct);
            var keys = readiness.ObservedPqKeySelection;
            counts["connectionsMatchedToAService"] = new { quantumSafe = keys.Hybrid + keys.PostQuantum, notQuantumSafe = keys.Classical, couldNotTell = keys.Unknown, keys.Total };
            counts["connectionsNotMatchedToAService"] = readiness.UnresolvedObservations;
            counts["servicesNeedingAction"] = readiness.ServicesNeedingAction.Count;
            var end = w.To ?? w.AsOf;
            var changed = await changes.ChangesAsync(end.AddDays(-1), end, w.AsOf, detail, access.Has(Permissions.ReadConnectors), ct);
            counts["changedInTheLastDayOfThePeriod"] = changed.Groups.ToDictionary(g => g.Kind switch
            {
                "systems" => "newSystems",
                "serverAddresses" => "newServerAddresses",
                "worseServers" => "serversThatGotWorse",
                "outsideDestinations" => "newOutsideDestinations",
                "programs" => "newPrograms",
                "certificates" => "newCertificates",
                "quietConnections" => "connectionsGoneQuiet",
                _ => "diversGoneQuiet",
            }, g => g.Total);
            if (names)
            {
                string[] order = ["negative", "conflicting", "untested", "offered"];
                rows["servers"] = [.. capability.Endpoints.OrderBy(e => Array.IndexOf(order, e.Status)).Select(e => new
                {
                    server = Plain(e.Hostname ?? e.AssetName),
                    port = e.Port,
                    system = Plain(e.SystemName ?? e.ServiceName),
                    result = e.Status switch { "offered" => "quantum-safe", "negative" => "not quantum-safe", "conflicting" => "tests disagree", _ => "not tested" },
                    provesWhoItIs = e.Authentication?.State switch { ServerAuthenticationDto.QuantumSafe => "quantum-safe", ServerAuthenticationDto.NotQuantumSafe => "not quantum-safe", _ => "not known" },
                })];
                rows["servicesNeedingAction"] = [.. readiness.ServicesNeedingAction.Select(s => new { service = Plain(s.Name), notQuantumSafe = s.KeySelection.Classical, couldNotTell = s.KeySelection.Unknown, partsNotSeen = s.UnobservedSegments })];
                rows["systemsNotFullyWatched"] = [.. coverage.Systems.Where(s => !s.Excluded && s.Status != "full").Select(s => new { system = Plain(s.Name), s.Status })];
            }
        }
        if (access.Has(Permissions.ReadHome))
        {
            var days = (await history.ReadAsync(new QueryWindow(null, w.To, w.AsOf), ct)).Days;
            object Day(CapabilityDayDto d) => new { d.Day, quantumSafe = d.All.Offered, notQuantumSafe = d.All.Negative, testsDisagree = d.All.Conflicting, notTested = d.All.Untested };
            if (days.Count > 1) counts["serversOverTheLast30Days"] = new { first = Day(days[0]), last = Day(days[^1]) };
        }
        if (access.Has(Permissions.ReadCode)) await AddCodeAsync(counts, rows, names, ct);
        var rights = new CbomRights(detail, access.Has(Permissions.ReadCode), false);
        if (rights.Kinds.Count > 0) await AddCbomsAsync(counts, rows, names, rights, w, ct);
        if (detail)
        {
            var traffic = await read.TrafficGroupsAsync(w, ct);
            counts["outgoingConnections"] = new { toOwnServices = traffic.Own, toOutsideServices = traffic.Outside, toUnmatchedDestinations = traffic.Unmatched };
            counts["incomingConnections"] = traffic.Inbound;
            var every = await inventory.CertificatesAsync(null, null, null, ct);
            // A certificate that a newer one has replaced is history, not something that has expired on a server.
            var certificates = every.Where(c => !c.Replaced).ToList();
            int Left(string? step) => certificates.Count(c => CertificateTimeLeft.Of(c) == step);
            // The same steps as the Certificates page.
            counts["certificates"] = new
            {
                total = certificates.Count,
                expired = Left(CertificateTimeLeft.Expired),
                expireWithin30Days = Left(CertificateTimeLeft.Month),
                expireIn31To90Days = Left(CertificateTimeLeft.Quarter),
                expireIn91DaysToAYear = Left(CertificateTimeLeft.Year),
                expireLater = Left(CertificateTimeLeft.Later),
                renewThemselves = Left(CertificateTimeLeft.Renews),
                noEndDate = Left(null),
                stopBeingTrustedBeforeTheyEndForAP256Authority = certificates.Count(c => c.ChainDistrust is { StopsEarly: true }),
                thatCouldNotBeJudgedFromTheChainOnRecord = certificates.Count(c => c.ChainDistrust is { Answer: ChainDistrustDto.Unknown, BeforeEnd: true }),
                replacedByANewerOneAndNotCounted = every.Count - certificates.Count,
                onlyThoseClosestToTheirEndDateAreCounted = every.Count >= InventoryQueries.MaxRows,
            };
            if (names)
            {
                rows["certificatesBySoonestEnd"] = [.. certificates.Where(c => CertificateTimeLeft.Of(c) is not (null or CertificateTimeLeft.Later or CertificateTimeLeft.Renews)).Select(c => new { subject = Plain(c.SubjectCommonName ?? c.SubjectAlternativeNames.FirstOrDefault()) ?? "no name", daysLeft = c.DaysToExpiry })];
                rows["destinationsNotQuantumSafe"] = [.. traffic.Destinations.Where(d => d.NotQuantumSafe + d.NotEncrypted > 0).OrderByDescending(d => d.NotQuantumSafe + d.NotEncrypted)
                    .Select(d => new { destination = Plain(d.Name), outsideService = d.Outside, d.Connections, d.NotQuantumSafe, d.NotEncrypted })];
            }
            counts["openQuestionsInUnplacedTraffic"] = (await work.MatchesAsync("open", null, ct)).Count;
            await AddSuppliersAsync(counts, today, ct);
        }
        if (access.Has(Permissions.ReadCertificates))
        {
            var (set, watched) = await alerts.CertificateAlertsAsync(ct);
            counts["certificateAlerts"] = new { set = set.Count, certificatesDueNow = watched.Count(c => set.Any(a => AlertQueries.Matches(a, c))) };
        }
        if (access.Has(Permissions.ReadConnectors))
        {
            counts["sourcesByStatus"] = (await inventory.ConnectorHealthAsync(null, ct)).CountBy(s => s.Status).ToDictionary();
            var divers = await db.Divers.AsNoTracking().Where(d => d.Status != DiverStatus.Revoked).Select(d => new { d.Kind, d.Status, d.LastSeenAt, d.EnrolledAt }).ToListAsync(ct);
            counts["diversByStatus"] = divers.CountBy(d => d.Status == DiverStatus.Connected && DiverSchedule.Overdue(d.Kind, d.LastSeenAt ?? d.EnrolledAt, now) ? "silent" : d.Status).ToDictionary();
        }
        if (access.Has(Permissions.ReadFindings))
        {
            // The findings page does this first too, so an exception that ran out is not still counted as in force.
            await workflow.ExpireDueAsync(ct);
            var findings = await work.FindingsAsync(new FindingFilter("active", null, null, null, null), ct);
            counts["openFindings"] = new { total = findings.Count, overdue = findings.Count(f => f.Overdue), withoutWorkStarted = findings.Count(f => f.WorkItem is null), byPurpose = findings.CountBy(f => f.Purpose).ToDictionary() };
            var items = await work.WorkItemsAsync("active", null, null, ct);
            counts["openWorkItems"] = new { total = items.Count, overdue = items.Count(i => i.Overdue), byStatus = items.CountBy(i => i.Status).ToDictionary() };
            var exceptions = await work.ExceptionsAsync(null, null, ct);
            counts["exceptionsByStatus"] = exceptions.CountBy(e => e.Status).ToDictionary();
            var policies = await work.PoliciesAsync(null, ct);
            counts["policies"] = new { total = policies.Count, active = policies.Count(p => p.ActiveVersion is not null) };
            if (names) rows["openFindingsInPriorityOrder"] = [.. findings.OrderBy(f => f.Priority.Rank).Select(f => new { finding = f.PublicId, service = Plain(f.ServiceName), f.Purpose, latestCheck = f.CurrentResult, f.Status, due = f.Deadline, f.Overdue })];
        }
        if (access.Has(Permissions.ReadPlan))
        {
            var milestones = (await planning.ScheduleAsync(ct)).Milestones;
            var open = milestones.Where(m => m.Status is "planned" or "inProgress").OrderBy(m => m.TargetDate).ToList();
            counts["planMilestones"] = new { done = milestones.Count(m => m.Status == "done"), open = open.Count, pastTheirDate = open.Count(m => m.TargetDate < today), expectedLate = open.Count(m => m.Late), nextDate = open.FirstOrDefault(m => m.TargetDate >= today)?.TargetDate };
            await AddGoalsAsync(counts, rows, names, ct);
            var threat = (await planning.ThreatDatesAsync(ct)).Current;
            counts["threatDate"] = new { date = threat?.Date, meaning = "The day from which this site assumes that a quantum computer can break today's public-key cryptography. It is this site's assumption, not a forecast. Null: nobody set one." };
            var obligations = await planning.ObligationsAsync(ct);
            counts["obligations"] = new { total = obligations.Items.Select(o => o.Key).Distinct().Count(), systemsAndServicesToDecide = obligations.Pending, obligations.Confirmed, obligations.NotApplicable };
            counts["sharedUpgradesByStatus"] = (await planning.UpgradesAsync(ct)).CountBy(u => u.Status).ToDictionary();
            if (names) rows["openMilestones"] = [.. open.Select(m => new { milestone = Plain(m.Key), service = Plain(m.ServiceName), m.Track, target = m.TargetDate, earliest = m.EarliestDate, m.Status })];
        }
        return Fit(counts, rows, names);
    }

    /// <summary>
    /// A project can be called by the address of its repository, a tool that reads a folder can call a product, its version or its supplier
    /// by that folder or by a branch, with somebody's account name in it, and a person can type an e-mail address. None of those leaves COVE:
    /// a name with a slash, a backslash, an at sign or a colon is not sent. Every name in a list passes through here.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(name))]
    internal static string? Plain(string? name) => name is null ? null : LooksLikeAddress(name) ? NotSent : name;
    private static bool LooksLikeAddress(string name) => name.AsSpan().ContainsAny("/\\@:");
    /// <summary>Whether a name of any kind may be in a request as it is. In the lists of the chat a long one is cut to <see cref="MaxName"/> instead.</summary>
    internal static bool MayLeave(string name) => name.Length <= MaxName && !LooksLikeAddress(name);
    internal const string NotSent = "a name that looks like an address, a path or an account, not sent";

    /// <summary>The most of a name that is sent. A longer one would push the rows of every list out.</summary>
    public const int MaxName = 100;

    /// <summary>A row with every text in it cut to <see cref="MaxName"/> characters.</summary>
    private static JsonNode? Cut(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Cut(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Cut)]),
        // Not through the middle of a character that takes two.
        JsonValue v when v.TryGetValue<string>(out var text) && text.Length > MaxName => JsonValue.Create(text[..(char.IsHighSurrogate(text[MaxName - 1]) ? MaxName - 1 : MaxName)] + "…"),
        _ => node?.DeepClone(),
    };

    /// <summary>The newest review of each project, as the Code page lists them. Of a finding only its kind, its verdict and the registry's name for it are used.</summary>
    private async Task AddCodeAsync(Dictionary<string, object> counts, Dictionary<string, IReadOnlyList<object>> rows, bool names, CancellationToken ct)
    {
        var reviews = await code.ListAsync(null, null, _ => false, ct) ?? [];
        static object Counted(IReadOnlyList<CodeCountsDto> of) => new
        {
            notQuantumSafe = of.Sum(c => c.Classical),
            weakToday = of.Sum(c => c.Weak),
            keysWrittenInTheCode = of.Sum(c => c.Keys),
            couldNotJudge = of.Sum(c => c.Unknown),
            quantumSafe = of.Sum(c => c.QuantumSafe),
            aQuantumComputerDoesNotBreak = of.Sum(c => c.Symmetric + c.Hash),
            total = of.Sum(c => c.Total),
        };
        static bool Complete(CodeScanDto r) => !CodeScanner.LeftUnread(r.CutReason);
        var uses = await codeSummary.UsesAsync([.. reviews.Select(r => r.Id)], ct);
        counts["codeReviews"] = new
        {
            projects = reviews.Count,
            onlyTheNewestProjectsAreCounted = reviews.Count >= CodeScanQueries.MaxRows,
            projectsNotReadInFull = reviews.Count(r => !Complete(r)),
            uses = Counted([.. reviews.Select(r => r.Counts)]),
            byKindOfUse = CodeFunction.All.Where(f => f != CodeFunction.HardCodedKey).Select(f => (Function: f, Uses: uses.Where(u => u.Function == f).ToList())).Where(f => f.Uses.Count > 0).ToDictionary(f => f.Function, f =>
            {
                int Of(Func<CodeUseCount, bool> which) => f.Uses.Where(which).Sum(u => u.Count);
                return new { notQuantumSafe = Of(u => u.Classification is CryptoClass.Classical), weakToday = Of(u => u.Weak), couldNotJudge = Of(u => u.Classification is CryptoClass.Unknown), quantumSafe = Of(u => !u.Weak && u.Classification is CryptoClass.Hybrid or CryptoClass.PostQuantum), aQuantumComputerDoesNotBreak = Of(u => u.Classification is CryptoClass.Symmetric or CryptoClass.HashFunction) };
            }),
            librariesThatNeedALook = reviews.Sum(r => r.Libraries.PublicKey),
            meaning = "Uses of cryptography read from source code, in the newest review of each project. A review reads patterns and can miss uses. Those that are weak today are in the other numbers too. Could not judge is unknown, never safe.",
        };
        if (!names) return;
        rows["codeProjects"] = [.. reviews.OrderByDescending(r => r.Counts.Keys).ThenByDescending(r => r.Counts.Classical).Select(r => new { project = Plain(r.Name), system = Plain(r.System?.Name), reviewed = DateOnly.FromDateTime(r.UploadedAt.UtcDateTime), readInFull = Complete(r), uses = Counted([r.Counts]) })];
        rows["mostCommonAlgorithmsInCode"] = [.. uses.SelectMany(u => CodeAlgorithmNames.Of(u.Function, u.Algorithm, u.Classification).Select(name => (Name: name, Use: u)))
            .GroupBy(u => (u.Name, u.Use.Classification, u.Use.Weak)).Select(g => (g.Key, Uses: g.Sum(u => u.Use.Count))).OrderByDescending(g => g.Uses).ThenBy(g => g.Key.Name, StringComparer.Ordinal)
            .Select(g => new
            {
                algorithm = g.Key.Name,
                g.Uses,
                result = g.Key.Classification switch { CryptoClass.Classical => "not quantum-safe", CryptoClass.Hybrid or CryptoClass.PostQuantum when g.Key.Weak => "withdrawn or broken, so not quantum-safe", CryptoClass.Hybrid or CryptoClass.PostQuantum => "quantum-safe", _ => "a quantum computer does not break it" },
                weakToday = g.Key.Weak,
            })];
    }

    private async Task AddCbomsAsync(Dictionary<string, object> counts, Dictionary<string, IReadOnlyList<object>> rows, bool names, CbomRights rights, QueryWindow w, CancellationToken ct)
    {
        var page = await cboms.ListAsync(rights, w, null, null, null, ct);
        int Of(string kind) => page.Items.Count(c => c.Kind == kind);
        static string Known(string origin) => origin switch { CbomOrigin.Observed => "seen", CbomOrigin.Code => "code", CbomOrigin.Identity => "sign-in or domain file", CbomOrigin.Stated => "stated by an owner or listed by a key service", _ => "supplier" };
        counts["cboms"] = new
        {
            page.Total,
            byKind = rights.Kinds.ToDictionary(k => k switch { CbomKind.Supplier => "fromSuppliers", CbomKind.Code => "fromCodeReviews", _ => "ofSystems" }, Of),
            onlyTheNewestAreCountedByKind = page.Cut,
            meaning = "Lists of the cryptography in a product, in code or in a system (CBOM). COVE puts the ones of systems together itself.",
        };
        if (!names) return;
        rows["systemCboms"] = [.. page.Items.Where(c => c.Kind == CbomKind.System).OrderByDescending(c => c.NotQuantumSafe).Select(c => new { system = Plain(c.Name), c.Assets, c.NotQuantumSafe, weakToday = c.Weak, keysWrittenInTheCode = c.Keys, couldNotJudge = c.Unknown, c.QuantumSafe, knownFrom = c.Origins.Select(Known) })];
        rows["supplierCboms"] = [.. page.Items.Where(c => c.Kind == CbomKind.Supplier).OrderByDescending(c => c.NotQuantumSafe).Select(c => new { product = Plain(c.Name), version = Plain(c.Version), supplier = Plain(c.SupplierName), system = Plain(c.System?.Name), c.Assets, c.NotQuantumSafe, weakToday = c.Weak, couldNotJudge = c.Unknown, c.QuantumSafe })];
    }

    /// <summary>In the words of the Plan page. A goal's own name and its rule's title are typed by people, so they are not sent.</summary>
    private async Task AddGoalsAsync(Dictionary<string, object> counts, Dictionary<string, IReadOnlyList<object>> rows, bool names, CancellationToken ct)
    {
        var all = GoalWords.ByUrgency(await goals.ListAsync(null, names, ct));
        static object Row(GoalDto g) => new { goal = GoalWords.Measure(g), scope = GoalWords.Scope(g), systems = g.Systems?.Select(s => Plain(s.Name)).Take(5), g.TargetDate, due = GoalWords.Due(g), progress = GoalWords.Progress(g) };
        var (total, met, pastTheirDate) = (all.Count, all.Count(g => g.Met), all.Count(g => !g.Met && g.DaysLeft < 0));
        // Without a name in it the most urgent ones can stand with the counts. With names they are in their list.
        counts["goals"] = names ? new { total, met, pastTheirDate } : new { total, met, pastTheirDate, mostUrgent = all.Take(5).Select(Row) };
        if (names) rows["goals"] = [.. all.Select(Row)];
    }

    /// <summary>What suppliers and owners stated, as counts only: products and data sets are often named by people.</summary>
    private async Task AddSuppliersAsync(Dictionary<string, object> counts, DateOnly today, CancellationToken ct)
    {
        var statements = await inventory.SuppliersAsync(null, ct);
        counts["suppliers"] = new
        {
            billsOfMaterials = (await inventory.BomsAsync(null, ct)).Count,
            statementsByKind = statements.CountBy(s => s.StatementKind).ToDictionary(),
            promisedDatesThatHavePassed = statements.Count(s => s.CommittedDate < today),
            meaning = "What suppliers say. It changes no result that COVE saw or tested.",
        };
        var products = (await planning.LifecycleAsync(ct)).Where(p => p.Deployed).Select(p => DateOnly.TryParse(p.EndOfSupportDate, System.Globalization.CultureInfo.InvariantCulture, out var ends) ? ends : (DateOnly?)null).ToList();
        counts["productVersionsInUse"] = new { total = products.Count, supportEnded = products.Count(d => d < today), supportEndsWithinAYear = products.Count(d => d >= today && d < today.AddYears(1)), endOfSupportNotKnown = products.Count(d => d is null) };
        var exposure = (await planning.ExposureAsync(today, null, ct)).Summary;
        counts["dataThatMustStaySecret"] = new
        {
            systems = exposure.Systems,
            secretPastTheThreatDate = exposure.Exposed,
            safe = exposure.Safe,
            cannotSay = exposure.CannotSay,
            systemsWhereNobodyStatedHowLong = exposure.NotStated,
            meaning = "Systems whose data must stay secret, by whether someone could record it now and read it after the threat date.",
        };
    }

    /// <summary>
    /// Shortens every list to the same length until the whole fits, after cutting each name in a row to <see cref="MaxName"/> characters. Written as JSON, which also escapes angle brackets,
    /// so a name found by a scan cannot close the block it is put in.
    /// </summary>
    public static AssistantFacts Fit(IReadOnlyDictionary<string, object> counts, IReadOnlyDictionary<string, IReadOnlyList<object>> rows, bool names)
    {
        for (var take = MaxRows; ; take--)
        {
            var lists = rows.ToDictionary(r => r.Key, r => new { shown = r.Value.Take(take).Select(row => Cut(JsonSerializer.SerializeToNode(row, JsonSerializerOptions.Web))), notShown = Math.Max(0, r.Value.Count - take) });
            var json = JsonSerializer.Serialize(new { namesWithheld = !names, counts, lists }, JsonSerializerOptions.Web);
            if (json.Length <= MaxLength || take == 0) return new AssistantFacts(json, names, rows.Values.Sum(r => Math.Max(0, r.Count - take)));
        }
    }
}
