using System.Diagnostics;
using System.Text.Json;
using Cove.Domain.Classification;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.ConnectorTests;

public class PayrollFixtureTests
{
    private static readonly JsonElement Expected = JsonDocument.Parse(File.ReadAllText(Repo.Fixture("payroll/expected.json"))).RootElement;

    [Fact]
    public async Task Every_file_reconciles_rows_to_accepted_rejected_and_duplicate()
    {
        var seen = new HashSet<(string Site, string Key, string Revision, string Digest)>();
        foreach (var path in Expected.GetProperty("importOrder").EnumerateArray().Select(p => p.GetString()!))
        {
            var expected = Expected.GetProperty("files").GetProperty(path);
            Assert.Equal(expected.GetProperty("adapter").GetString(), Adapters.For(path).Describe().Kind);
            await Import(expected);
            if (expected.TryGetProperty("secondImport", out var second)) await Import(second);

            async Task Import(JsonElement counts)
            {
                var rows = await Adapters.ReadFixture("payroll/" + path);
                var fresh = rows.Count(r => r.Record is { } x && seen.Add((path[..4], x.NativeKey, x.SourceRevision, x.ContentDigest)));
                Assert.Equal(counts.GetProperty("rows").GetInt32(), rows.Count);
                Assert.Equal(counts.GetProperty("rejected").GetInt32(), rows.Count(r => r.Rejection is not null));
                Assert.Equal(counts.GetProperty("accepted").GetInt32(), fresh);
                Assert.Equal(counts.GetProperty("duplicate").GetInt32(), rows.Count(r => r.Record is not null) - fresh);
            }
        }
    }

    [Theory]
    [InlineData("west", "Payroll")]
    [InlineData("east", "Benefits Portal")]
    public async Task Service_flows_reduce_to_the_expected_numbers(string site, string serviceName)
    {
        var (records, flows) = await LoadSite(site);
        var service = Assert.Single(records.OfType<ServiceRecord>(), s => s.Name == serviceName);
        var (attributed, unresolved) = Attribute(records, flows, service);
        var expected = site == "west" ? Expected.GetProperty("west").GetProperty("payroll") : Expected.GetProperty("east");

        Assert.Equal(expected.GetProperty("serviceSysId").GetString(), service.NativeKey);
        Assert.Equal(expected.GetProperty("logicalFlows").GetInt32(), attributed.Count);
        foreach (var bucket in expected.GetProperty("classification").EnumerateObject())
            Assert.Equal(bucket.Value.GetInt32(), attributed.Count(f => Class(f) == bucket.Name));
        var selection = expected.GetProperty("observedPqKeySelection");
        var pq = attributed.Count(f => AlgorithmRegistry.IsPqSelection(Class(f)));
        Assert.Equal(selection.GetProperty("numerator").GetInt32(), pq);
        Assert.Equal(selection.GetProperty("rate").GetDouble(), (double)pq / attributed.Count, 10);

        var confirmed = attributed.Where(f => f.HandshakeCompletion == HandshakeCompletion.EndpointConfirmed).ToList();
        Assert.Equal(expected.GetProperty("endpointConfirmed").GetProperty("total").GetInt32(), confirmed.Count);
        Assert.Equal(expected.GetProperty("endpointConfirmed").GetProperty("hybrid").GetInt32(), confirmed.Count(f => Class(f) == CryptoClass.Hybrid));
        Assert.Equal(expected.GetProperty("endpointConfirmed").GetProperty("classical").GetInt32(), confirmed.Count(f => Class(f) == CryptoClass.Classical));
        if (site == "east")
        {
            Assert.Empty(unresolved);
            Assert.Equal(expected.GetProperty("flows").EnumerateArray().Select(f => f.GetString()), attributed.Select(f => f.NativeKey));
            return;
        }

        Assert.Equal(expected.GetProperty("notEndpointConfirmed").GetProperty("total").GetInt32(), attributed.Count - confirmed.Count);
        Assert.Equal(Expected.GetProperty("west").GetProperty("logicalFlowsAllServices").GetInt32(), flows.Count);
        Assert.Equal(Expected.GetProperty("west").GetProperty("unresolvedNativeKeys").EnumerateArray().Select(k => k.GetString()!).Order(),
            unresolved.Select(f => f.NativeKey).Order());

        // Release comes from the inventory: the install on the observing workstation whose process name matches.
        var assets = records.OfType<AssetRecord>().ToDictionary(a => a.Name);
        string Release(FlowRecord flow)
        {
            var install = Assert.Single(records.OfType<DeploymentRecord>(), d =>
                d.AssetNativeKey == assets[flow.Computer].NativeKey && d.ProcessNames.Contains(flow.SourceProcess!.Name));
            return $"{install.Product}|{install.Release}";
        }
        Assert.Equal(expected.GetProperty("classicalByRelease").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32()),
            attributed.Where(f => Class(f) == CryptoClass.Classical).CountBy(Release).ToDictionary());
        foreach (var flow in expected.GetProperty("flows").EnumerateArray())
        {
            var actual = Assert.Single(attributed, f => f.NativeKey == flow.GetProperty("nativeKey").GetString());
            Assert.Equal(flow.GetProperty("computer").GetString(), actual.Computer);
            Assert.Equal(flow.GetProperty("selectedGroup").GetString(), actual.SelectedGroup);
            Assert.Equal(flow.GetProperty("completion").GetString(), actual.HandshakeCompletion);
            Assert.Equal(flow.GetProperty("release").GetString(), Release(actual));
            Assert.Null(actual.HandshakeSignature);
            Assert.Contains(actual.Uncertainty, r => r.StartsWith("handshakeSignature:", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Replay_keeps_identity_and_metric_fields()
    {
        var before = (await Adapters.ReadFixture("payroll/west/cipherazzi-baseline-a.jsonl")).Select(r => r.Record).OfType<FlowRecord>().ToDictionary(f => f.NativeKey);
        var replay = (await Adapters.ReadFixture("payroll/west/cipherazzi-replay.jsonl")).Select(r => Assert.IsType<FlowRecord>(r.Record)).ToList();
        var expected = Expected.GetProperty("replay");

        var sent = replay[0];
        Assert.Equal(expected.GetProperty("retransmittedNativeKey").GetString(), sent.NativeKey);
        Assert.Equal(Canonical.Serialize(before[sent.NativeKey] with { RowLocator = sent.RowLocator }), Canonical.Serialize(sent));

        var updated = replay[1];
        var original = before[updated.NativeKey];
        Assert.Equal(expected.GetProperty("updatedNativeKey").GetString(), updated.NativeKey);
        Assert.Equal(expected.GetProperty("updatedRevision").GetInt64(), updated.RevisionOrder);
        Assert.True(updated.RevisionOrder > original.RevisionOrder);
        Assert.True(updated.LastSeen > original.LastSeen);
        Assert.NotEqual(original.ContentDigest, updated.ContentDigest);
        Assert.Equal((original.SelectedGroup, original.HandshakeCompletion, original.PeerVerification, original.ObservedAt),
            (updated.SelectedGroup, updated.HandshakeCompletion, updated.PeerVerification, updated.ObservedAt));
    }

    [Fact]
    public async Task Resume_continues_after_the_given_offset_with_identical_rows()
    {
        foreach (var path in new[] { "payroll/west/cipherazzi-baseline-a.jsonl", "payroll/west/cmdb-snapshot.json" })
        {
            var all = await Adapters.ReadFixture(path);
            var rest = await Adapters.ReadFixture(path, resumeAfter: 9);
            Assert.Equal(all.Skip(10).Select(r => (r.Offset, r.RowLocator, Canonical.Serialize(r.Record!))),
                rest.Select(r => (r.Offset, r.RowLocator, Canonical.Serialize(r.Record!))));
        }
    }

    [Fact]
    public async Task Generator_reproduces_the_checked_in_fixtures()
    {
        using var check = Process.Start(new ProcessStartInfo("bash", [Repo.Fixture("payroll/check.sh")])
        { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = check.StandardOutput.ReadToEndAsync();
        var errors = check.StandardError.ReadToEndAsync();
        await check.WaitForExitAsync();
        Assert.True(check.ExitCode == 0, await output + await errors);
    }

    private static string Class(FlowRecord flow) => AlgorithmRegistry.ClassifyGroup(flow.SelectedGroup, flow.SelectedGroupId).Classification;

    private static async Task<(List<NormalizedRecord> Records, List<FlowRecord> Flows)> LoadSite(string site)
    {
        var records = new List<NormalizedRecord>();
        foreach (var path in Expected.GetProperty("importOrder").EnumerateArray().Select(p => p.GetString()!).Where(p => p.StartsWith(site, StringComparison.Ordinal)))
            records.AddRange((await Adapters.ReadFixture("payroll/" + path)).Select(r => r.Record!));
        var flows = records.OfType<FlowRecord>().GroupBy(f => f.NativeKey).Select(g => g.MaxBy(f => f.RevisionOrder)!).ToList();
        return (records, flows);
    }

    /// <summary>A stand-in for the pipeline's matching: endpoint by host and port, and a known client of the segment.</summary>
    private static (List<FlowRecord> Attributed, List<FlowRecord> Unresolved) Attribute(List<NormalizedRecord> records, List<FlowRecord> flows, ServiceRecord service)
    {
        var assets = records.OfType<AssetRecord>().ToDictionary(a => a.Name);
        ServiceSegmentRecord? Match(FlowRecord flow) => records.OfType<ServiceSegmentRecord>().SingleOrDefault(s =>
            s.TargetEndpoint.Hostname == flow.Sni && s.TargetEndpoint.Port == flow.DestinationPort &&
            assets.TryGetValue(flow.Computer, out var client) && client.ClientGroup == s.InitiatorClientGroup);
        return (flows.Where(f => Match(f)?.ServiceNativeKey == service.NativeKey).ToList(), flows.Where(f => Match(f) is null).ToList());
    }
}
