using System.Text.Json;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Cipherazzi;

/// <summary>
/// Decides what a connection event proves about handshake completion. Only an endpoint report that the collector
/// matched to this connection confirms it. A visible negotiation never does. See docs/connectors/cipherazzi.md.
/// </summary>
internal static class CompletionEvidence
{
    private enum Outcome { None, Completed, Failed, Conflicting }

    /// <summary>Alerts that are not, on their own, evidence of a failed handshake.</summary>
    private static readonly HashSet<string> InconclusiveAlerts =
        new(["close_notify", "user_canceled", "unrecognized_name", "100"], StringComparer.Ordinal);

    public static (string Completion, string PeerVerification) Evaluate(FieldReader? evidence, string? alert, string? state,
        bool negotiated, int maxConfirmations, List<string> reasons)
    {
        // "Raw" entries describe application-level encryption, not a TLS handshake.
        var reports = (evidence?.Objects("endpoint_confirmations", maxConfirmations) ?? [])
            .Where(report => report.Text("protocol") != "Raw")
            .Select(report => (Success: report.Boolean("success"), Role: report.Text("local_role"), Verified: PeerVerified(report)))
            .Where(report => report.Success is not null).ToList();
        var peer = Peer(evidence, [.. reports.Where(r => r.Success == true).Select(r => (r.Role, r.Verified))], reasons);

        var listed = (reports.Any(r => r.Success == true), reports.Any(r => r.Success == false)) switch
        {
            (true, true) => Outcome.Conflicting,
            (true, false) => Outcome.Completed,
            (false, true) => Outcome.Failed,
            _ => Outcome.None,
        };
        var summaryText = evidence?.Text("handshake_confirmation");
        var summary = summaryText switch
        {
            "Endpoint confirmed completion" => Outcome.Completed,
            "Endpoint confirmed failure" => Outcome.Failed,
            "Conflicting endpoint outcomes" => Outcome.Conflicting,
            _ => Outcome.None,
        };
        // The list may be omitted when oversized, so the summary stands alone. The reverse needs an absent summary.
        var outcome = listed == Outcome.None || listed == summary ? summary
            : summaryText is null ? listed : Outcome.Conflicting;

        switch (outcome)
        {
            case Outcome.Completed:
                return (HandshakeCompletion.EndpointConfirmed, peer);
            case Outcome.Failed:
                reasons.Add("handshakeCompletion: an endpoint reported failure for this connection");
                return (HandshakeCompletion.Failed, peer);
            case Outcome.Conflicting:
                reasons.Add("handshakeCompletion: endpoint reports for this connection disagree");
                return (HandshakeCompletion.Unknown, peer);
        }
        if (alert is not null && !InconclusiveAlerts.Contains(alert))
        {
            reasons.Add("handshakeCompletion: a failure alert was visible during the negotiation");
            return (HandshakeCompletion.Failed, peer);
        }
        if (state is "ssl2_error" or "ssh_no_common_algorithm")
        {
            reasons.Add("handshakeCompletion: the captured negotiation ended in an error");
            return (HandshakeCompletion.Failed, peer);
        }
        if (alert is not null) reasons.Add("handshakeCompletion: an alert was visible that does not by itself prove failure");
        if (negotiated)
        {
            reasons.Add("handshakeCompletion: a negotiation was observed but no endpoint confirmed that it completed");
            return (HandshakeCompletion.Unconfirmed, peer);
        }
        reasons.Add("handshakeCompletion: no server selection was observed and no endpoint reported an outcome");
        return (HandshakeCompletion.Unknown, peer);
    }

    /// <summary>Upstream publishes 1, 0 or -1 (not reported). A JSON boolean is accepted as well.</summary>
    public static bool? PeerVerified(FieldReader? row) => row?.KindOf("peer_verified") switch
    {
        JsonValueKind.True or JsonValueKind.False => row.Boolean("peer_verified"),
        _ => row?.Integer("peer_verified", -1, 1) switch { 1 => true, 0 => false, _ => null },
    };

    /// <summary>
    /// The client's decision about the server is the one that matters for a service path, so client reports win
    /// over a server's statement about its client.
    /// </summary>
    private static string Peer(FieldReader? evidence, IReadOnlyList<(string? Role, bool? Verified)> reports, List<string> reasons)
    {
        var known = reports.Where(r => r.Verified is not null).ToList();
        var client = known.Where(r => r.Role == "Client").ToList();
        var decisions = (client.Count > 0 ? client : known).Select(r => r.Verified!.Value).Distinct().ToList();
        if (decisions.Count == 0 && PeerVerified(evidence) is { } single) decisions.Add(single);
        if (decisions.Count == 1) return decisions[0] ? PeerVerification.Verified : PeerVerification.NotVerified;
        reasons.Add(decisions.Count == 0
            ? "peerVerification: no endpoint reported whether it verified its peer"
            : "peerVerification: endpoint reports for this connection disagree");
        return PeerVerification.Unknown;
    }
}
