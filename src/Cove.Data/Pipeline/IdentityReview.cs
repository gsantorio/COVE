using System.Text.Json;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>A person's answer to whether two records of different connections are one thing, and what follows from any change of what counts.</summary>
public sealed class IdentityReview(CoveDbContext db, ISiteContext site, IdentityReconciler identities, Correlator correlator, RecordPublisher publisher, PolicyEvaluator evaluator, TimeProvider clock)
{
    /// <summary>True when this question is about two inventory records and not about one observed connection.</summary>
    public Task<bool> AsksAsync(Guid candidateId, CancellationToken ct) => db.MatchCandidates.AnyAsync(m => m.Id == candidateId && (m.SubjectKind == "asset" || m.SubjectKind == "system"), ct);

    /// <summary>Confirm: the record is the chosen one and is counted with it. Reject: they are two things and COVE does not ask again. Reverse: the question is open again.</summary>
    public async Task DecideAsync(Guid candidateId, string decision, Guid? chosenId, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw WorkflowException.Invalid("reason_required", "Record the reason for this decision.");
        if (decision is not ("confirm" or "reject" or "reverse")) throw WorkflowException.Invalid("invalid_decision", "Decision must be confirm, reject or reverse.");
        var why = reason.Trim() is { Length: > 1000 } text ? text[..1000] : reason.Trim();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await identities.LockAsync(ct);
            var now = clock.GetUtcNow();
            var candidate = await db.MatchCandidates.FirstOrDefaultAsync(m => m.Id == candidateId, ct) ?? throw WorkflowException.NotFound("Match candidate");
            NativeEntity row = candidate.SubjectKind == "asset"
                ? await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == candidate.SubjectId, ct) ?? throw WorkflowException.NotFound("Asset")
                : await db.Systems.AsNoTracking().FirstOrDefaultAsync(a => a.Id == candidate.SubjectId, ct) ?? throw WorkflowException.NotFound("System");
            if (decision == "reverse" && candidate.Status is not ("confirmed" or "rejected")) throw WorkflowException.Conflict("nothing_to_reverse", "There is no decision to reverse.");
            if (decision != "reverse" && candidate.Status != "open") throw WorkflowException.Conflict("already_decided", "This question already has an answer. Reverse it first.");
            if (decision == "confirm")
            {
                using var offered = JsonDocument.Parse(candidate.CandidatesJson ?? "[]");
                if (chosenId is null || !offered.RootElement.EnumerateArray().Any(o => o.GetProperty("assetId").GetGuid() == chosenId)) throw WorkflowException.Invalid("asset_required", "Choose one of the records the question offers.");
            }
            var key = IdentityReconciler.DecisionKey(candidate.SubjectKind, row);
            foreach (var previous in await db.MatchDecisions.Where(d => d.SubjectKey == key && d.Aspect == candidate.Aspect && d.SupersededAt == null).ToListAsync(ct)) previous.SupersededAt = now;
            db.MatchDecisions.Add(new MatchDecision { MatchCandidateId = candidate.Id, SubjectKey = key, Aspect = candidate.Aspect, Decision = decision, ChosenAssetId = decision == "confirm" ? chosenId : null, Reviewer = site.Actor, Reason = why, At = now });
            candidate.Status = decision switch { "confirm" => "confirmed", "reject" => "rejected", _ => "open" };
            candidate.DecidedAt = now;
            candidate.DecidedBy = site.Actor;
            candidate.DecisionReason = why;
            db.AuditEvents.Add(Audit.Event(site, now, "match." + decision, "matchCandidate", candidate.Id.ToString(), null, new { candidate.Aspect }));
            await db.SaveChangesAsync(ct);
            await SettleAsync((await identities.ReconcileAsync(now, ct)).FlowIds, now, ct);
            await tx.CommitAsync(ct);
        });
    }

    /// <summary>Matches these connections and all that still wait again, ties evidence again, and assesses what moved. In the caller's transaction.</summary>
    public async Task SettleAsync(IEnumerable<Guid> flowIds, DateTimeOffset now, CancellationToken ct)
    {
        var flows = flowIds.Union(await correlator.PendingFlowIdsAsync(ct)).ToList();
        await correlator.CorrelateAsync(flows, now, ct);
        await publisher.LinkEvidenceAsync(ct);
        await evaluator.OnFlowsChangedAsync(flows, ct);
        await db.SaveChangesAsync(ct);
    }
}
