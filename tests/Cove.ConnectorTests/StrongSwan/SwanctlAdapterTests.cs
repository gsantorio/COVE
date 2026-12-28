using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.StrongSwan;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests.StrongSwan;

public class SwanctlAdapterTests
{
    private static readonly string Good = File.ReadAllText(Repo.Fixture("vpn/west/swanctl.txt"));
    private static readonly JsonElement Expected = JsonDocument.Parse(File.ReadAllText(Repo.Fixture("vpn/expected.json"))).RootElement;

    public static TheoryData<string> Files() => new(Expected.EnumerateObject().Select(p => p.Name));
    private static Task<List<AdapterRow>> Read(string text) => new SwanctlAdapter().ReadText(text);
    private static List<EvidenceFactRecord> Facts(IEnumerable<AdapterRow> rows) => [.. rows.Select(r => r.Record).OfType<EvidenceFactRecord>()];
    private static EvidenceFactRecord Named(IEnumerable<EvidenceFactRecord> facts, string name, string state) => facts.First(f => f.Attributes["tunnelName"] == name && f.EvidenceState == state);

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Every_fixture_comes_out_as_expected_and_nothing_planted_gets_through(string path)
    {
        var expected = Expected.GetProperty(path);
        var text = File.ReadAllText(Repo.Fixture("vpn/" + path));
        if (expected.TryGetProperty("documentError", out var code))
        {
            var error = await Assert.ThrowsAsync<AdapterDocumentException>(() => Read(text));
            Assert.Equal(code.GetString(), error.Code);
            Assert.DoesNotContain("PLANTED", error.Message, StringComparison.Ordinal);
            return;
        }
        var rows = await Read(text);
        Assert.Equal(expected.GetProperty("accepted").GetInt32(), Facts(rows).Count);
        Assert.Equal(expected.GetProperty("rejected").EnumerateArray().Select(r => r.GetString()), rows.Where(r => r.Rejection is not null).Select(r => r.Rejection!.Code));
        // Peer identities, people, the ID of a post-quantum key: read past, never kept.
        Assert.DoesNotContain("PLANTED", JsonSerializer.Serialize(rows.Select(r => new { Record = (object?)r.Record, r.Rejection })), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_is_in_use_and_what_is_configured_stay_apart()
    {
        var facts = Facts(await Read(Good));
        Assert.Equal([(EvidenceState.Configured, 5), (EvidenceState.Observed, 5)], facts.GroupBy(f => f.EvidenceState).Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal));
        Assert.All(facts, f => Assert.Equal(("gw-payroll-01", FactSubjects.Asset, FactKinds.VpnTunnel), (f.SubjectKey, f.SubjectType, f.FactKind)));
        Assert.All(facts, f => Assert.All(f.Attributes.Keys, k => Assert.Contains(k, FactKinds.Attributes[FactKinds.VpnTunnel])));

        var used = Named(facts, "branch-east", EvidenceState.Observed).Attributes;
        Assert.Equal(("CURVE_25519", "ML_KEM_768", "AES_GCM_16-256", "2", "192.0.2.10", "198.51.100.20", "no"),
            (used["keyExchange"], used["additionalKeyExchanges"], used["encryption"], used["ikeVersion"], used["localGateway"], used["remoteGateway"], used["postQuantumPresharedKey"]));
        Assert.False(used.ContainsKey("authentication"));
        Assert.False(used.ContainsKey("integrity"));

        // --list-conns does not print the key exchange, so it stays unknown.
        var configured = Named(facts, "branch-east", EvidenceState.Configured);
        Assert.False(configured.Attributes.ContainsKey("keyExchange"));
        Assert.Contains(configured.Uncertainty, u => u.StartsWith("keyExchange:", StringComparison.Ordinal));
        Assert.Equal(("publicKey", "no", "no", "14400"), (configured.Attributes["authentication"], configured.Attributes["usesPresharedKey"], configured.Attributes["postQuantumPresharedKey"], configured.Attributes["lifetimeSeconds"]));
    }

    [Fact]
    public async Task A_post_quantum_preshared_key_is_required_optional_or_absent()
    {
        var facts = Facts(await Read(Good));
        Assert.Equal("yes", Named(facts, "bank", EvidenceState.Observed).Attributes["postQuantumPresharedKey"]);
        Assert.Equal("yes", Named(facts, "bank", EvidenceState.Configured).Attributes["postQuantumPresharedKey"]);
        var partner = Named(facts, "partner", EvidenceState.Configured).Attributes;
        Assert.Equal(("optional", "presharedKey", "yes"), (partner["postQuantumPresharedKey"], partner["authentication"], partner["usesPresharedKey"]));
        Assert.False(partner.ContainsKey("remoteGateway"));
    }

    [Fact]
    public async Task An_old_tunnel_keeps_its_cipher_integrity_and_lifetime()
    {
        var facts = Facts(await Read(Good));
        var used = Named(facts, "old-site", EvidenceState.Observed).Attributes;
        Assert.Equal(("1", "MODP_1024", "3DES_CBC", "HMAC_SHA1_96"), (used["ikeVersion"], used["keyExchange"], used["encryption"], used["integrity"]));
        Assert.Equal(("1", "10800"), (Named(facts, "old-site", EvidenceState.Configured).Attributes["ikeVersion"], Named(facts, "old-site", EvidenceState.Configured).Attributes["lifetimeSeconds"]));
    }

    [Fact]
    public async Task People_who_dial_in_are_one_tunnel_without_a_name_or_an_address()
    {
        var staff = Facts(await Read(Good)).Where(f => f.Attributes["tunnelName"] == "staff" && f.EvidenceState == EvidenceState.Observed).ToList();
        Assert.Equal(2, staff.Count);
        Assert.Single(staff.Select(f => (f.NativeKey, f.SourceRevision)).Distinct());
        Assert.All(staff, f => Assert.False(f.Attributes.ContainsKey("remoteGateway")));
        Assert.DoesNotContain("203.0.113.10", JsonSerializer.Serialize(staff), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tunnel_seen_again_later_is_the_same_tunnel_with_a_new_date()
    {
        var first = Named(Facts(await Read(Good)), "branch-east", EvidenceState.Observed);
        var later = Assert.Single(Facts(await Read(File.ReadAllText(Repo.Fixture("vpn/west/swanctl-later.txt")))));
        Assert.Equal(first.NativeKey, later.NativeKey);
        Assert.NotEqual(first.SourceRevision, later.SourceRevision);
        Assert.True(later.ObservedAt > first.ObservedAt);
    }

    [Theory]
    [InlineData("CONNECTING")]
    [InlineData("DELETING")]
    [InlineData("REKEYED")]
    public async Task A_tunnel_that_is_not_up_is_never_in_use(string state)
    {
        var rows = await Read(Good.Replace("ESTABLISHED", state, StringComparison.Ordinal));
        Assert.DoesNotContain(Facts(rows), f => f.EvidenceState == EvidenceState.Observed);
        Assert.Equal(5, rows.Count(r => r.Rejection is { Field: "state" }));
    }

    [Fact]
    public async Task A_list_that_resumes_gives_the_rest_and_only_that()
    {
        var all = await Read(Good);
        var rest = await new SwanctlAdapter().ReadAll(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Good)), null, null, all[3].Offset);
        Assert.Equal(all.Skip(4).Select(r => r.Record!.NativeKey), rest.Select(r => r.Record!.NativeKey));
    }
}
