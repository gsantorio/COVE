using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Cove.IntegrationTests;

/// <summary>VPN tunnels from strongSwan's lists and from the owner template, through the real import route to the list. Synthetic fixtures only.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class TunnelTests(CoveFixture fx) : IAsyncLifetime
{
    private readonly List<string> _made = [];

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Other tests count the statements of this site, so each connection is removed, and with it its tunnels.</summary>
    public async Task DisposeAsync()
    {
        var admin = await fx.SignInAsync("demo:admin");
        foreach (var id in _made)
        {
            var preview = await admin.GetAsync("west", $"/api/v1/connectors/{id}/removal");
            var removed = await admin.SendAsync(HttpMethod.Post, "west", $"/api/v1/connectors/{id}/removal",
                JsonContent.Create(new { name = preview.GetProperty("name").GetString(), version = preview.GetProperty("version").GetString() }));
            Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        }
        var left = (await (await fx.SignInAsync("demo:ana.west")).GetAsync("west", Url)).GetProperty("items").EnumerateArray();
        Assert.DoesNotContain(left, t => Text(t, "source")!.StartsWith("it-", StringComparison.Ordinal));
    }

    private const string Url = "/api/v1/tunnels";
    private string Fixture(string path) => Path.Combine(fx.RepoRoot, "fixtures", path);
    private static string? Text(JsonElement tunnel, string name) => tunnel.GetProperty(name).GetString();

    private async Task ConnectAsync(CoveClient admin, string code, string kind)
    {
        var created = await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/connectors", JsonContent.Create(new { code, name = code + " (test)", adapterKind = kind }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        _made.Add((await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!);
    }

    private static async Task<(List<JsonElement> Items, int Earlier)> ListAsync(CoveClient reader, string code)
    {
        var list = await reader.GetAsync("west", Url);
        Assert.Equal(list.GetProperty("total").GetInt32(), list.GetProperty("items").GetArrayLength());
        return ([.. list.GetProperty("items").EnumerateArray().Where(t => Text(t, "source") == code + " (test)")], list.GetProperty("earlier").GetInt32());
    }

    private static JsonElement One(IEnumerable<JsonElement> items, string name, string state) => Assert.Single(items, t => Text(t, "name") == name && Text(t, "evidenceState") == state);

    [Fact]
    public async Task Tunnels_a_gateway_reports_are_judged_and_an_older_list_never_counts_as_now()
    {
        var (admin, ops, ana) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"), await fx.SignInAsync("demo:ana.west"));
        await ConnectAsync(admin, "it-swanctl", "strongswan.swanctl");
        var run = await ops.ImportFileAsync("west", "it-swanctl", Fixture("vpn/west/swanctl.txt"));
        // Ten blocks: the two people on "staff" are one tunnel.
        Assert.Equal((9, 1), (run.GetProperty("counts").GetProperty("accepted").GetInt32(), run.GetProperty("counts").GetProperty("duplicate").GetInt32()));

        var (items, before) = await ListAsync(ana, "it-swanctl");
        Assert.Equal(9, items.Count);
        var east = One(items, "branch-east", "observed");
        Assert.Equal(("quantumSafe", "no", "unknown", "gw-payroll-01"), (Text(east, "keyExchangeState"), Text(east, "postQuantumPresharedKey"), Text(east, "authenticationState"), Text(east, "subject")));
        Assert.Equal("Payroll", Text(east, "systemName"));
        // The preshared key protects in its own way and never turns the key exchange into a quantum-safe one.
        var bank = One(items, "bank", "observed");
        Assert.Equal(("notQuantumSafe", "yes"), (Text(bank, "keyExchangeState"), Text(bank, "postQuantumPresharedKey")));
        // The settings do not name the key exchange, and what is in use does not fill the gap.
        Assert.Equal("unknown", Text(One(items, "branch-east", "configured"), "keyExchangeState"));
        Assert.Equal(("optional", "sharedKey"), (Text(One(items, "partner", "configured"), "postQuantumPresharedKey"), Text(One(items, "partner", "configured"), "authenticationState")));
        Assert.True(One(items, "old-site", "observed").GetProperty("weak").GetArrayLength() >= 3);

        // The next list has only one tunnel in use. The three others are counted as earlier, the settings stay as they were.
        await ops.ImportFileAsync("west", "it-swanctl", Fixture("vpn/west/swanctl-later.txt"));
        var (later, earlier) = await ListAsync(ana, "it-swanctl");
        Assert.Equal("2026-12-02T18:00:00", One(later, "branch-east", "observed").GetProperty("observedAt").GetDateTimeOffset().ToString("s"));
        Assert.Single(later, t => Text(t, "evidenceState") == "observed");
        Assert.Equal((6, 3), (later.Count, earlier - before));

        // A file with a key is refused whole.
        var text = await File.ReadAllTextAsync(Fixture("vpn/malformed/session-key.txt"));
        var refused = await ops.ImportFileAsync("west", "it-swanctl", "key.txt", expect: "failed", bytes: Encoding.UTF8.GetBytes(text));
        Assert.Contains("prohibited_content", refused.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("PLANTED", refused.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(6, (await ListAsync(ana, "it-swanctl")).Items.Count);
    }

    [Fact]
    public async Task Tunnels_a_person_states_stay_statements_and_expired_ones_are_left_out()
    {
        var (admin, ops, ana) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"), await fx.SignInAsync("demo:ana.west"));
        await ConnectAsync(admin, "it-tunnel-facts", "cove.facts");
        static object Tunnel(string name, string? validTo, object attributes) => new { kind = "vpnTunnel", subjectType = "system", subjectKey = "Payroll", id = name, validTo, attributes };
        byte[] File(string at, params object[] facts) => JsonSerializer.SerializeToUtf8Bytes(new { schema = "cove.facts/1", sourceId = "it-tunnel-facts", generatedAt = at, facts });
        await ops.ImportFileAsync("west", "it-tunnel-facts", "one.json", bytes: File("2026-12-01T18:00:00Z",
            Tunnel("Stated hybrid", null, new { tunnelName = "Stated hybrid", keyExchange = "group19", additionalKeyExchanges = "36", authentication = "rsa" }),
            Tunnel("Choice", null, new { tunnelName = "Choice", keyExchange = "group36; group14" }),
            Tunnel("Gone", "2026-01-31", new { tunnelName = "Gone", keyExchange = "group14" })));
        await ops.ImportFileAsync("west", "it-tunnel-facts", "two.json", bytes: File("2026-12-02T18:00:00Z", Tunnel("Unnamed", null, new { tunnelName = "Unnamed", remoteGateway = "peer.example.test" })));

        var (items, _) = await ListAsync(ana, "it-tunnel-facts");
        Assert.Equal(["Choice", "Stated hybrid", "Unnamed"], items.Select(t => Text(t, "name")));
        Assert.All(items, t => Assert.Equal(("declared", "Payroll"), (Text(t, "evidenceState"), Text(t, "systemName"))));
        Assert.Equal(["notQuantumSafe", "quantumSafe", "unknown"], items.Select(t => Text(t, "keyExchangeState")));
        Assert.Equal("notQuantumSafe", Text(items[1], "authenticationState"));
        Assert.Contains("group14", Text(items[0], "keyExchangeReason"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tunnels_need_the_right_to_read_details_and_stay_in_their_site()
    {
        var (admin, ops) = (await fx.SignInAsync("demo:admin"), await fx.SignInAsync("demo:ops"));
        await ConnectAsync(admin, "it-tunnel-site", "strongswan.swanctl");
        await ops.ImportFileAsync("west", "it-tunnel-site", Fixture("vpn/west/swanctl-later.txt"));

        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync("demo:exec.west")).SendAsync(HttpMethod.Get, "west", Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.SignInAsync("demo:helpdesk.west")).SendAsync(HttpMethod.Get, "west", Url)).StatusCode);
        var eli = await fx.SignInAsync("demo:eli.east");
        Assert.Equal(0, (await eli.GetAsync("east", Url)).GetProperty("total").GetInt32());
        var across = await eli.SendAsync(HttpMethod.Get, "west", Url);
        Assert.NotEqual(HttpStatusCode.OK, across.StatusCode);
        Assert.DoesNotContain("branch-east", await across.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Single((await ListAsync(await fx.SignInAsync("demo:ana.west"), "it-tunnel-site")).Items);
    }
}
