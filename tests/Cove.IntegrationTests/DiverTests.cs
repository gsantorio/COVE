using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cove.Data;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>
/// Divers against the real database and worker: who may request one, that the install token works once and only in
/// its site, that the stand-in's delivery goes through the ordinary import, and that revoking ends its access.
/// </summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class DiverTests(CoveFixture fx)
{
    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static HttpRequestMessage AsDiver(HttpMethod method, string path, string key, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.TryAddWithoutValidation("Authorization", "Diver " + key);
        return request;
    }

    /// <summary>Owner's decision, 2026-12-24: a public name is tested only while a platform administrator has it listed, with a stated basis.</summary>
    [Fact]
    public async Task A_public_name_is_tested_only_while_an_administrator_has_listed_it_with_a_stated_basis()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var ops = await fx.SignInAsync("demo:ops");
        var host = fx.AnonymousClient().Http;
        var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind = "tls-scan", name = "Names scan", target = "172.20.5.0/24" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var made = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = made.GetProperty("diver").GetProperty("id").GetGuid();
        var token = made.GetProperty("install").GetProperty("token").GetString()!;
        var script = await (await host.GetAsync("/divers/install/" + token)).Content.ReadAsStringAsync();
        Assert.Contains("/divers/names", script, StringComparison.Ordinal);
        var key = (await (await host.PostAsync("/divers/enrol", Json(new { token, hostname = "scan-host", version = "tls-scan 4" }))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        var names = $"/api/v1/divers/{id}/names";

        // Listing a name is an administrator's statement. An operator cannot make it, and nothing is listed without
        // the statement, a basis, and one plain host name.
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.SendAsync(HttpMethod.Post, "east", names, Json(new { name = "www.example.test", basis = "owned", confirmed = true }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = "www.example.test", basis = "owned" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = "www.example.test", basis = "owned", confirmed = false }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = "www.example.test", confirmed = true }))).StatusCode);
        foreach (var bad in new[] { "203.0.113.7", "203.0.113.0/24", "*.example.test", "https://www.example.test", "www.example.test; rm -rf /", "localhost", "intranet", "a b.example.test", "$(id).example.test" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = bad, basis = "owned", confirmed = true }))).StatusCode);
        // A diver of another site, or of another kind, has no list.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.SendAsync(HttpMethod.Post, "west", names, Json(new { name = "www.example.test", basis = "owned", confirmed = true }))).StatusCode);

        var added = await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = " WWW.Example.Test. ", basis = "owned", confirmed = true }));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Equal("www.example.test", (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = "www.example.test", basis = "permitted", confirmed = true }))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = "shop.example.test", basis = "permitted", confirmed = true }))).StatusCode);

        // The diver is given exactly that list, and only with its key.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetAsync("/divers/names")).StatusCode);
        Assert.Equal("shop.example.test\nwww.example.test\n", await (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/names", key))).Content.ReadAsStringAsync());

        static string Scan(string id, string hosts, string states = "") =>
            "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"" + id + "\",\"scanner\":\"COVE scan diver 4\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"172.20.5.0/24\",\"startedAt\":\"2026-12-01T06:00:00Z\",\"hosts\":[" + hosts + "],\"publicNames\":[" + states + "]}";
        static string Public(string name, string extra = "") =>
            "{\"public\":true,\"address\":\"203.0.113.7\",\"hostname\":\"" + name + "\",\"hostnameSource\":\"listed\",\"openUnread\":[],\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-01T06:00:05Z\",\"protocol\":\"TLSv1.3\",\"cipher\":\"TLS_AES_256_GCM_SHA384\",\"group\":\"X25519MLKEM768\",\"sni\":\"" + name + "\",\"groupsAccepted\":[\"X25519MLKEM768\",\"X25519\"],\"groupsRefused\":[]}],\"ssh\":[]" + extra + "}";
        async Task<HttpResponseMessage> SendAsync(string body) => await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(body, Encoding.UTF8, "application/json")));

        // What the server refuses whatever the diver's host says: a name that is not listed, an address outside the
        // range passed off as a range host, and a document that says one thing twice. Nothing of such a scan is kept.
        foreach (var outside in new[]
        {
            Scan("n-1", Public("other.example.test")),
            Scan("n-2", "{\"address\":\"203.0.113.9\",\"hostname\":\"sneaked.example.test\",\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-01T06:00:05Z\",\"protocol\":\"TLSv1.3\",\"groupsAccepted\":[\"X25519\"],\"groupsRefused\":[]}]}"),
            Scan("n-3", Public("www.example.test", ",\"public\":false")),
            Scan("n-4", Public("www.example.test") + "," + Public("other.example.test")),
            "not json",
        })
        {
            var refused = await SendAsync(outside);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Equal("outside_scope", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }

        // A listed name, with a host inside the range beside it, is kept. The name is the system; its address is not.
        var kept = await SendAsync(Scan("n-5", Public("www.example.test") +
            ",{\"address\":\"172.20.5.9\",\"hostname\":\"inside.example.test\",\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-01T06:00:06Z\",\"protocol\":\"TLSv1.3\",\"groupsAccepted\":[\"X25519\"],\"groupsRefused\":[\"X25519MLKEM768\"]}]}",
            "{\"name\":\"www.example.test\",\"state\":\"tested\"},{\"name\":\"shop.example.test\",\"state\":\"noAnswer\"},{\"name\":\"other.example.test\",\"state\":\"tested\"}"));
        Assert.Equal(HttpStatusCode.Accepted, kept.StatusCode);
        var import = (await kept.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!;
        Assert.Equal("succeeded", await admin.WaitAsync("east", import));
        Assert.Equal(0, (await admin.GetAsync("east", "/api/v1/imports/" + import)).GetProperty("counts").GetProperty("rejected").GetInt32());
        var all = await fx.SignInAsync("demo:all");
        var endpoints = (await all.GetAsync("east", "/api/v1/capability?" + CoveFixture.Window)).GetProperty("endpoints").EnumerateArray().ToList();
        Assert.Equal("offered", Assert.Single(endpoints, e => e.GetProperty("hostname").GetString() == "www.example.test").GetProperty("status").GetString());
        Assert.DoesNotContain(endpoints, e => e.GetProperty("hostname").GetString() is "other.example.test" or "sneaked.example.test");
        var asset = Assert.Single((await all.GetAsync("east", "/api/v1/assets?limit=500")).GetProperty("items").EnumerateArray(), a => a.GetProperty("name").GetString() == "www.example.test");
        Assert.DoesNotContain("203.0.113.7", asset.GetRawText().Replace("answered from 203.0.113.7", "", StringComparison.Ordinal), StringComparison.Ordinal);

        // What became of each listed name is shown beside it; a state for a name that is not listed is ignored.
        var list = (await ops.GetAsync("east", names)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([("shop.example.test", "permitted", "noAnswer"), ("www.example.test", "owned", "tested")],
            list.Select(n => (n.GetProperty("name").GetString()!, n.GetProperty("basis").GetString()!, n.GetProperty("lastState").GetString()!)));
        Assert.All(list, n => Assert.Equal("demo:admin", n.GetProperty("addedBy").GetString()));

        // Taking a name off the list stops it: the diver is no longer given it, and a scan that still holds it is refused.
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.SendAsync(HttpMethod.Delete, "east", names + "/www.example.test")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Delete, "east", names + "/www.example.test")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.SendAsync(HttpMethod.Delete, "east", names + "/www.example.test")).StatusCode);
        Assert.Equal("shop.example.test\n", await (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/names", key))).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(Scan("n-6", Public("www.example.test")))).StatusCode);
        // It can be listed again, by a new statement.
        Assert.Equal(HttpStatusCode.Created, (await admin.SendAsync(HttpMethod.Post, "east", names, Json(new { name = "www.example.test", basis = "permitted", confirmed = true }))).StatusCode);

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "east").Select(s => s.Id).FirstAsync(), "test", "system");
        var audit = await db.AuditEvents.AsNoTracking().Where(a => a.ResourceKind == "diver" && a.ResourceId == id.ToString()).OrderBy(a => a.At).Select(a => new { a.Action, a.Actor }).ToListAsync();
        Assert.Equal(3, audit.Count(a => a.Action == "diver.public_name_added" && a.Actor == "demo:admin"));
        Assert.Equal(1, audit.Count(a => a.Action == "diver.public_name_removed" && a.Actor == "demo:admin"));
        Assert.Equal(6, audit.Count(a => a.Action == "diver.delivery_refused"));
    }

    [Fact]
    public async Task A_requested_diver_enrols_once_delivers_through_the_import_and_stops_when_revoked()
    {
        var ops = await fx.SignInAsync("demo:ops");
        var host = fx.AnonymousClient().Http;

        // Only a platform administrator may deploy one, and the target must be stated. An operator may revoke.
        var admin = await fx.SignInAsync("demo:admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.SendAsync(HttpMethod.Post, "west", "/api/v1/divers", Json(new { kind = "cipherazzi", name = "x", target = "y" }))).StatusCode);
        var ana = await fx.SignInAsync("demo:ana.west");
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.SendAsync(HttpMethod.Post, "west", "/api/v1/divers", Json(new { kind = "cipherazzi", name = "x", target = "y" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/divers", Json(new { kind = "cipherazzi", name = "Lab diver" }))).StatusCode);

        var created = await admin.SendAsync(HttpMethod.Post, "west", "/api/v1/divers", Json(new { kind = "cipherazzi", name = "Lab diver", target = "lab-host-01, its own connections only" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("diver").GetProperty("id").GetGuid();
        var token = body.GetProperty("install").GetProperty("token").GetString()!;
        Assert.Equal("awaiting", body.GetProperty("diver").GetProperty("status").GetString());
        Assert.True(body.GetProperty("diver").GetProperty("standIn").GetBoolean());

        // The token is kept only as a digest, and the other site cannot see the diver.
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            var row = await db.Divers.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);
            Assert.True(row is null || (row.EnrolTokenHash != token && row.EnrolTokenHash!.Length == 64));
        }
        var east = await ops.GetAsync("east", "/api/v1/divers");
        Assert.DoesNotContain(east.GetProperty("items").EnumerateArray(), d => d.GetProperty("id").GetGuid() == id);

        // COVE holds the installer; a token moved to another site, or altered, gets nothing.
        var script = await host.GetAsync("/divers/install/" + token);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Contains("stand-in", await script.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync("/divers/install/east" + token[token.IndexOf('.')..])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.PostAsync("/divers/enrol", Json(new { token = token + "x" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.PostAsync("/divers/enrol", Json(new { token = "east" + token[token.IndexOf('.')..] }))).StatusCode);

        var enrolled = await host.PostAsync("/divers/enrol", Json(new { token, hostname = "lab-host-01", version = "stand-in 1" }));
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var key = (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        // One use: the same token neither enrolls again nor serves the installer.
        Assert.Equal(HttpStatusCode.Forbidden, (await host.PostAsync("/divers/enrol", Json(new { token }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync("/divers/install/" + token)).StatusCode);

        // A key is nothing in another site, and nothing when altered.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/sample", "east" + key[key.IndexOf('.')..]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/sample", key + "x"))).StatusCode);
        // It opens nothing in the people's API.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(AsDiver(HttpMethod.Get, "/api/v1/services", key))).StatusCode);

        var before = (await ops.GetAsync("west", "/api/v1/readiness?from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z")).GetProperty("observedPqKeySelection").GetProperty("total").GetInt32();
        var sample = await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/sample", key));
        Assert.Equal(HttpStatusCode.OK, sample.StatusCode);
        var delivered = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new ByteArrayContent(await sample.Content.ReadAsByteArrayAsync())));
        Assert.Equal(HttpStatusCode.Accepted, delivered.StatusCode);
        var import = (await delivered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!;
        // A stand-in's sample is checked and never published, so the site's figures do not move.
        Assert.Equal("previewed", await ops.WaitAsync("west", import));
        Assert.Equal(before, (await ops.GetAsync("west", "/api/v1/readiness?from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z")).GetProperty("observedPqKeySelection").GetProperty("total").GetInt32());

        var listed = (await ops.GetAsync("west", "/api/v1/divers")).GetProperty("items").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == id);
        Assert.Equal("connected", listed.GetProperty("status").GetString());
        Assert.Equal("lab-host-01", listed.GetProperty("hostname").GetString());
        Assert.NotEqual(JsonValueKind.Null, listed.GetProperty("lastDeliveryAt").ValueKind);

        // An enrolled diver can be given a new install command. The diver keeps working until the command is used
        // on another computer; that computer then holds the only key, and the diver and its history stay the same.
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.SendAsync(HttpMethod.Post, "west", $"/api/v1/divers/{id}/install")).StatusCode);
        var again = await admin.SendAsync(HttpMethod.Post, "west", $"/api/v1/divers/{id}/install");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var second = (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/divers/install/" + second)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/sample", key))).StatusCode);
        var moved = await host.PostAsync("/divers/enrol", Json(new { token = second, hostname = "lab-host-02", version = "stand-in 2" }));
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var newKey = (await moved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/sample", key))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/sample", newKey))).StatusCode);
        var afterMove = (await ops.GetAsync("west", "/api/v1/divers")).GetProperty("items").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == id);
        Assert.Equal("lab-host-02", afterMove.GetProperty("hostname").GetString());
        Assert.NotEqual(JsonValueKind.Null, afterMove.GetProperty("lastDeliveryAt").ValueKind);
        key = newKey;

        // Revoking ends the key at once, and a revoked diver is never installed again.
        // Every step was written to the audit log with the stated target.
        Assert.Equal(HttpStatusCode.OK, (await ops.SendAsync(HttpMethod.Post, "west", $"/api/v1/divers/{id}/revoke")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent("{}")))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.SendAsync(HttpMethod.Post, "west", $"/api/v1/divers/{id}/install")).StatusCode);
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(await db.Sites.Where(s => s.Code == "west").Select(s => s.Id).FirstAsync(), "test", "system");
            var actions = await db.AuditEvents.AsNoTracking().Where(a => a.ResourceKind == "diver" && a.ResourceId == id.ToString()).Select(a => a.Action).ToListAsync();
            Assert.Contains("diver.requested", actions);
            Assert.Contains("diver.enrolled", actions);
            Assert.Contains("diver.install_reissued", actions);
            Assert.Contains("diver.revoked", actions);
        }
    }

    [Fact]
    public async Task The_scan_diver_takes_only_a_small_private_range_and_its_delivery_is_committed()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var host = fx.AnonymousClient().Http;
        // The range is written into a script, so it is a private IPv4 block of at most 1024 addresses and nothing else.
        foreach (var range in new[] { "the lab", "8.8.8.0/24", "10.0.0.0/8", "192.168.50.0/24; rm -rf /", "192.168.50.0/33" })
        {
            var refused = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind = "tls-scan", name = "Scan", target = range }));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }
        var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind = "tls-scan", name = "East scan", target = "192.168.50.77/24" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("diver").GetProperty("standIn").GetBoolean());
        // Stored in canonical form: the network, not the address that was typed.
        Assert.Equal("192.168.50.0/24", body.GetProperty("diver").GetProperty("target").GetString());
        var token = body.GetProperty("install").GetProperty("token").GetString()!;
        var id = body.GetProperty("diver").GetProperty("id").GetGuid();

        var script = await (await host.GetAsync("/divers/install/" + token)).Content.ReadAsStringAsync();
        Assert.Contains("RANGE=\"192.168.50.0/24\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@RANGE@", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@TOKEN@", script, StringComparison.Ordinal);

        var enrolled = await host.PostAsync("/divers/enrol", Json(new { token, hostname = "scan-host", version = "tls-scan 1" }));
        var key = (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        // A real diver has no recorded sample to fetch.
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(AsDiver(HttpMethod.Get, "/divers/sample", key))).StatusCode);
        // An empty scan (nothing answered) is a real delivery: committed, with no records.
        var empty = "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"t-1\",\"scanner\":\"COVE TLS scan diver 1\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"192.168.50.0/24\",\"startedAt\":\"2026-12-01T03:00:00Z\",\"hosts\":[]}";
        var delivered = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(empty, Encoding.UTF8, "application/json")));
        Assert.Equal(HttpStatusCode.Accepted, delivered.StatusCode);
        var import = (await delivered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!;
        Assert.Equal("succeeded", await admin.WaitAsync("east", import));

        // The diver enrolled as an older version, so COVE says it can be updated. Once the host runs the version this
        // build ships, the diver says so with its next call and the notice goes away, without a new enrollment.
        async Task<JsonElement> ScanDiverAsync() => (await admin.GetAsync("east", "/api/v1/divers")).GetProperty("items").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == id);
        Assert.True((await ScanDiverAsync()).GetProperty("updateAvailable").GetBoolean());
        var hello = AsDiver(HttpMethod.Post, "/divers/hello", key);
        hello.Headers.TryAddWithoutValidation("X-Cove-Diver-Version", "tls-scan 5 (OpenSSL 3.5.0)");
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(hello)).StatusCode);
        var updated = await ScanDiverAsync();
        Assert.False(updated.GetProperty("updateAvailable").GetBoolean());
        Assert.Equal("tls-scan 5 (OpenSSL 3.5.0)", updated.GetProperty("reportedVersion").GetString());

        // Three scans of one host: it is named alpha, then beta, then alpha again, and its certificate is renewed on the way.
        async Task ScanAsync(string time, string name, char certificate)
        {
            var doc = "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"t-" + time + "\",\"scanner\":\"COVE TLS scan diver 1\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"192.168.50.0/24\",\"startedAt\":\"2026-12-" + time + ":00:00Z\",\"hosts\":[" +
                "{\"address\":\"192.168.50.10\",\"hostname\":\"" + name + "\",\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-" + time + ":00:05Z\",\"protocol\":\"TLSv1.3\",\"groupsAccepted\":[\"X25519\"],\"groupsRefused\":[\"X25519MLKEM768\"]," +
                "\"certificate\":{\"sha256\":\"" + new string(certificate, 64) + "\",\"subject\":\"renewed.example.test\",\"issuer\":\"Example Test CA\",\"notBefore\":\"2026-01-01T00:00:00Z\",\"notAfter\":\"2027-06-01T00:00:00Z\",\"serial\":\"0" + certificate + "\",\"keyAlgorithm\":\"rsaEncryption\",\"keyBits\":2048,\"signatureAlgorithm\":\"sha256WithRSAEncryption\",\"names\":[]}}]}]}";
            var sent = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(doc, Encoding.UTF8, "application/json")));
            Assert.Equal("succeeded", await admin.WaitAsync("east", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));
        }
        // A machine that answers only SSH is found too, with the operating system its greeting names and what it offers.
        var linux = "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"t-ssh\",\"scanner\":\"COVE scan diver 2\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"192.168.50.0/24\",\"startedAt\":\"2026-12-01T03:30:00Z\",\"hosts\":[" +
            "{\"address\":\"192.168.50.44\",\"hostname\":\"build-box.example.test\",\"hostnameSource\":\"dns\",\"endpoints\":[],\"ssh\":[{\"port\":22,\"observedAt\":\"2026-12-01T03:30:05Z\",\"banner\":\"SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13.5\",\"kex\":[\"sntrup761x25519-sha512@openssh.com\",\"curve25519-sha256\"],\"hostKeys\":[\"ssh-ed25519\",\"ssh-rsa\"],\"ciphers\":[\"aes256-ctr\",\"aes128-cbc\"],\"macs\":[\"hmac-sha2-256\",\"hmac-md5\"]}]}]}";
        var sshSent = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(linux, Encoding.UTF8, "application/json")));
        Assert.Equal("succeeded", await admin.WaitAsync("east", (await sshSent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));
        var box = (await (await fx.SignInAsync("demo:all")).GetAsync("east", "/api/v1/capability?" + CoveFixture.Window)).GetProperty("endpoints").EnumerateArray().Single(e => e.GetProperty("hostname").GetString() == "build-box.example.test");
        Assert.Equal(("SSH", "Linux (Ubuntu)", "offered", 22), (box.GetProperty("protocol").GetString(), box.GetProperty("operatingSystem").GetString(), box.GetProperty("status").GetString(), box.GetProperty("port").GetInt32()));
        Assert.Equal("sntrup761x25519-sha512@openssh.com", box.GetProperty("offeredGroups").EnumerateArray().Single().GetString());
        // A sound hybrid, and not a NIST standard: the console tells it apart from ML-KEM.
        Assert.Equal("other", box.GetProperty("standard").GetString());
        // What the scan said beyond the result travels with it, so the owner reads the advice where the server is listed.
        var notes = box.GetProperty("evidence")[0].GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.Contains(notes, n => n.StartsWith("advice:", StringComparison.Ordinal) && n.Contains("not a NIST standard", StringComparison.Ordinal));
        // The rest of the greeting is kept as well: what it signs with, its ciphers and its MACs, and which are weak today.
        string[] Listed(string name) => [.. box.GetProperty("evidence")[0].GetProperty(name).EnumerateArray().Select(v => v.GetString()!)];
        Assert.Equal(["ssh-ed25519", "ssh-rsa"], Listed("hostKeys"));
        Assert.Equal(["aes256-ctr", "aes128-cbc"], Listed("ciphers"));
        Assert.Equal(["hmac-sha2-256", "hmac-md5"], Listed("macs"));
        Assert.All(new[] { "ssh-rsa", "aes128-cbc", "hmac-md5" }, weak => Assert.Contains(notes, n => n.StartsWith("weak:", StringComparison.Ordinal) && n.Contains(weak, StringComparison.Ordinal)));
        Assert.Equal("notQuantumSafe", box.GetProperty("authentication").GetProperty("state").GetString());

        // Quantum-safe key exchange says nothing of the certificate: a classical one is a fact of its own beside it.
        var both = "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"t-both\",\"scanner\":\"COVE scan diver 5\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"192.168.50.0/24\",\"startedAt\":\"2026-12-01T03:35:00Z\",\"hosts\":[" +
            "{\"address\":\"192.168.50.47\",\"hostname\":\"half-ready.example.test\",\"hostnameSource\":\"dns\",\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-01T03:35:05Z\",\"protocol\":\"TLSv1.3\",\"group\":\"X25519MLKEM768\",\"signature\":\"rsa_pss_rsae_sha256\",\"groupsAccepted\":[\"X25519MLKEM768\"],\"groupsRefused\":[]," +
            "\"certificate\":{\"sha256\":\"" + new string('d', 64) + "\",\"subject\":\"half-ready.example.test\",\"issuer\":\"Example Test CA\",\"notBefore\":\"2026-01-01T00:00:00Z\",\"notAfter\":\"2027-06-01T00:00:00Z\",\"serial\":\"0D\",\"keyAlgorithm\":\"rsaEncryption\",\"keyBits\":2048,\"signatureAlgorithm\":\"sha256WithRSAEncryption\",\"names\":[]}}]}]}";
        var bothSent = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(both, Encoding.UTF8, "application/json")));
        Assert.Equal("succeeded", await admin.WaitAsync("east", (await bothSent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));
        var half = (await (await fx.SignInAsync("demo:all")).GetAsync("east", "/api/v1/capability?" + CoveFixture.Window)).GetProperty("endpoints").EnumerateArray().Single(e => e.GetProperty("hostname").GetString() == "half-ready.example.test");
        var proof = half.GetProperty("authentication");
        Assert.Equal(("offered", "notQuantumSafe", "rsa_pss_rsae_sha256", 2048), (half.GetProperty("status").GetString(), proof.GetProperty("state").GetString(), proof.GetProperty("signature").GetString(), proof.GetProperty("keyBits").GetInt32()));

        // A server whose only post-quantum offer is a withdrawn draft is not counted as quantum-safe, and one that speaks
        // TLS 1.2 at most never is, whatever the document claims.
        var old = "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"t-old\",\"scanner\":\"COVE scan diver 3\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"192.168.50.0/24\",\"startedAt\":\"2026-12-01T03:40:00Z\",\"hosts\":[" +
            "{\"address\":\"192.168.50.45\",\"hostname\":\"draft-box.example.test\",\"hostnameSource\":\"dns\",\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-01T03:40:05Z\",\"protocol\":\"TLSv1.3\",\"groupsAccepted\":[\"X25519Kyber768Draft00\",\"X25519\"],\"groupsRefused\":[\"X25519MLKEM768\"]}]}," +
            "{\"address\":\"192.168.50.46\",\"hostname\":\"legacy-box.example.test\",\"hostnameSource\":\"dns\",\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-01T03:40:06Z\",\"protocol\":\"TLSv1.2\",\"cipher\":\"AES256-GCM-SHA384\",\"groupsAccepted\":[\"X25519MLKEM768\",\"X25519\"],\"groupsRefused\":[]}]}]}";
        var oldSent = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(old, Encoding.UTF8, "application/json")));
        Assert.Equal("succeeded", await admin.WaitAsync("east", (await oldSent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));
        var tested = (await (await fx.SignInAsync("demo:all")).GetAsync("east", "/api/v1/capability?" + CoveFixture.Window)).GetProperty("endpoints").EnumerateArray().ToList();
        var draft = tested.Single(e => e.GetProperty("hostname").GetString() == "draft-box.example.test");
        Assert.Equal(("negative", "obsolete"), (draft.GetProperty("status").GetString(), draft.GetProperty("standard").GetString()));
        Assert.Contains("withdrawn draft", draft.GetProperty("reason").GetString(), StringComparison.Ordinal);
        var legacy = tested.Single(e => e.GetProperty("hostname").GetString() == "legacy-box.example.test");
        Assert.Equal("negative", legacy.GetProperty("status").GetString());
        Assert.Empty(legacy.GetProperty("offeredGroups").EnumerateArray());
        var why = legacy.GetProperty("evidence")[0].GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.Contains(why, n => n.Contains("speaks TLSv1.2 at most", StringComparison.Ordinal));
        Assert.Contains(why, n => n.StartsWith("key exchange:", StringComparison.Ordinal) && n.Contains("RSA key transport", StringComparison.Ordinal));

        await ScanAsync("01T04", "alpha.example.test", 'a');
        await ScanAsync("01T05", "beta.example.test", 'b');
        // Later than two certificates in turn at one address would explain.
        await ScanAsync("12T06", "alpha.example.test", 'b');
        var reader = await fx.SignInAsync("demo:eli.east");
        // A name that comes back is the name again: the third scan is not mistaken for a copy of the first.
        var names = (await reader.GetAsync("east", "/api/v1/assets")).GetProperty("items").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToList();
        Assert.Contains("alpha.example.test", names);
        Assert.DoesNotContain("beta.example.test", names);
        // An alert speaks for the certificate the host presents now, not the one it replaced.
        var alert = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/certificate-alerts", Json(new { name = "Renewed", daysBefore = 3650, subjectContains = "renewed.example" }));
        var alertId = (await alert.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var firing = (await reader.GetAsync("east", "/api/v1/certificate-alerts")).GetProperty("items").EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == alertId).GetProperty("firing");
        Assert.Contains("alpha.example.test:443", Assert.Single(firing.EnumerateArray()).GetProperty("addresses").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Delete, "east", $"/api/v1/certificate-alerts/{alertId}", null)).StatusCode);
        // The list says the same: the certificate the host no longer presents is marked replaced, the one it presents is not.
        var renewed = (await reader.GetAsync("east", "/api/v1/certificates?search=renewed")).GetProperty("items").EnumerateArray()
            .ToDictionary(c => c.GetProperty("sha256").GetString()![0], c => c.GetProperty("replaced").GetBoolean());
        Assert.Equal((true, false), (renewed['a'], renewed['b']));
    }

    [Fact]
    public async Task The_windows_cipherazzi_diver_gets_a_powershell_installer_and_its_events_are_committed()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var host = fx.AnonymousClient().Http;
        var kinds = (await admin.GetAsync("east", "/api/v1/divers/kinds")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal("windows", kinds.Single(k => k.GetProperty("kind").GetString() == "cipherazzi-windows").GetProperty("platform").GetString());
        Assert.Equal("posix", kinds.Single(k => k.GetProperty("kind").GetString() == "tls-scan").GetProperty("platform").GetString());
        var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind = "cipherazzi-windows", name = "East Windows", target = "WS-EAST-01" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("install").GetProperty("token").GetString()!;
        var script = await (await host.GetAsync("/divers/install/" + token)).Content.ReadAsStringAsync();
        Assert.Contains("Get-WinEvent", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@CODE@", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@TOKEN@", script, StringComparison.Ordinal);
        var enrolled = await host.PostAsync("/divers/enrol", Json(new { token, hostname = "WS-EAST-01", version = "cipherazzi-windows 1" }));
        var key = (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        var events = await File.ReadAllBytesAsync(Path.Combine(fx.RepoRoot, "src", "Cove.Api", "Divers", "Samples", "cipherazzi.sample.jsonl"));
        var content = new ByteArrayContent(events);
        content.Headers.ContentType = new("application/x-ndjson");
        var delivered = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, content));
        Assert.Equal(HttpStatusCode.Accepted, delivered.StatusCode);
        var import = (await delivered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!;
        Assert.Equal("succeeded", await admin.WaitAsync("east", import));

        // Automatic discovery: the computers that reported and the places they connected to are added without anyone
        // describing them first, so their connections are matched on arrival.
        var reader = await fx.SignInAsync("demo:eli.east");
        var assets = (await reader.GetAsync("east", "/api/v1/assets")).GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(assets, a => a.GetProperty("name").GetString() == "ws-011" && a.GetProperty("assetClass").GetString() == "workstation");
        var matched = await reader.GetAsync("east", "/api/v1/observations?matchStatus=matched&" + CoveFixture.Window);
        var seen = await reader.GetAsync("east", "/api/v1/observations?" + CoveFixture.Window);
        Assert.True(matched.GetProperty("total").GetInt32() > 0);
        Assert.Equal(seen.GetProperty("total").GetInt32(), matched.GetProperty("total").GetInt32());
        // Sending the same events again adds nothing: what was discovered is recognized, not made twice.
        var again = new ByteArrayContent(events);
        again.Headers.ContentType = new("application/x-ndjson");
        var repeat = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, again));
        await admin.WaitAsync("east", (await repeat.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!);
        Assert.Equal(assets.Count, (await reader.GetAsync("east", "/api/v1/assets")).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Forwarding_divers_send_zeek_logs_and_certificate_files_through_the_same_import_as_an_upload()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var host = fx.AnonymousClient().Http;
        var kinds = (await admin.GetAsync("east", "/api/v1/divers/kinds")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(60, kinds.Single(k => k.GetProperty("kind").GetString() == "zeek-forward").GetProperty("reportsEveryMinutes").GetInt32());
        Assert.Equal(1440, kinds.Single(k => k.GetProperty("kind").GetString() == "certificate-forward").GetProperty("reportsEveryMinutes").GetInt32());

        async Task<int> DeliverAsync(string kind, string target, string fixture, string contentType)
        {
            var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind, name = "East " + kind, target }));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await created.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("diver").GetProperty("standIn").GetBoolean());
            var token = body.GetProperty("install").GetProperty("token").GetString()!;
            var script = await (await host.GetAsync("/divers/install/" + token)).Content.ReadAsStringAsync();
            Assert.Contains("MODE=\"" + kind + "\"", script, StringComparison.Ordinal);
            Assert.DoesNotContain("@KIND@", script, StringComparison.Ordinal);
            Assert.DoesNotContain("@CODE@", script, StringComparison.Ordinal);
            Assert.DoesNotContain("@TOKEN@", script, StringComparison.Ordinal);
            var enrolled = await host.PostAsync("/divers/enrol", Json(new { token, hostname = "sensor-east", version = kind + " 1" }));
            var key = (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
            var content = new ByteArrayContent(await File.ReadAllBytesAsync(Path.Combine(fx.RepoRoot, "fixtures", fixture)));
            content.Headers.ContentType = new(contentType);
            var delivered = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, content));
            Assert.Equal(HttpStatusCode.Accepted, delivered.StatusCode);
            var import = (await delivered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!;
            Assert.Equal("succeeded", await admin.WaitAsync("east", import));
            return (await admin.GetAsync("east", "/api/v1/imports/" + import)).GetProperty("counts").GetProperty("accepted").GetInt32();
        }

        // The log a real Zeek 9 sensor wrote of five test handshakes, and a file of two certificates.
        Assert.Equal(5, await DeliverAsync("zeek-forward", "sensor-east, the server network", "zeek/real/ssl.tsv", "text/plain"));
        Assert.Equal(2, await DeliverAsync("certificate-forward", "pki-east, /srv/certificates", "certificates/bundle.crt", "application/x-pem-file"));
    }

    [Fact]
    public async Task Traffic_adds_what_it_shows_once_and_gives_way_when_a_scan_describes_the_same_device()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var reader = await fx.SignInAsync("demo:eli.east");
        var host = fx.AnonymousClient().Http;
        async Task<string> EnrolAsync(string kind, string name, string target)
        {
            var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind, name, target }));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            // A second diver of the same kind on the same target would report everything twice, so it is refused.
            Assert.Equal(HttpStatusCode.Conflict, (await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind, name = name + " again", target }))).StatusCode);
            var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("install").GetProperty("token").GetString()!;
            var enrolled = await host.PostAsync("/divers/enrol", Json(new { token, hostname = "disc-host", version = kind + " 1" }));
            return (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        }
        async Task DeliverAsync(string key, string body, string type)
        {
            var sent = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(body, Encoding.UTF8, type)));
            Assert.Equal("succeeded", await admin.WaitAsync("east", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));
        }
        async Task<List<JsonElement>> AssetsAsync() => [.. (await reader.GetAsync("east", "/api/v1/assets?limit=500")).GetProperty("items").EnumerateArray()];
        async Task<List<JsonElement>> DestinationsAsync() => [.. (await reader.GetAsync("east", "/api/v1/traffic-groups?" + CoveFixture.Window)).GetProperty("destinations").EnumerateArray()];

        // The recorded traffic, from another sensor database: one computer reaches a device by its address with no
        // name, one reaches api.newco-cdn.example and the rest files.newco-cdn.example. Nobody has described any of them.
        var windows = await EnrolAsync("cipherazzi-windows", "Discovery Windows", "WS-DISC-01");
        var sample = await File.ReadAllTextAsync(Path.Combine(fx.RepoRoot, "src", "Cove.Api", "Divers", "Samples", "cipherazzi.sample.jsonl"));
        var events = string.Join('\n', sample.Split('\n').Select(line => line.Replace("87ea334b2ea954554acccb1db34ac9dc", "97ea334b2ea954554acccb1db34ac9dc")
            .Replace("\"sni\":\"payroll.example.test\"", line.Contains("ws-011") ? "\"sni\":\"\"" : line.Contains("ws-012") ? "\"sni\":\"api.newco-cdn.example\"" : "\"sni\":\"files.newco-cdn.example\"")
            .Replace("198.51.100.20", line.Contains("ws-011") ? "10.20.30.9" : "198.51.100.20")));
        await DeliverAsync(windows, events, "application/x-ndjson");

        // Two names of one company are one outside service. The device reached by address is a system of its own.
        var assets = await AssetsAsync();
        Assert.Equal(["api.newco-cdn.example", "files.newco-cdn.example"], assets.Where(a => a.GetProperty("systemName").GetString() == "newco-cdn.example").Select(a => a.GetProperty("name").GetString()).Order());
        Assert.Null(Assert.Single(assets, a => a.GetProperty("name").GetString() == "10.20.30.9").GetProperty("retiredAt").GetString());
        var destinations = await DestinationsAsync();
        Assert.True(Assert.Single(destinations, d => d.GetProperty("name").GetString() == "newco-cdn.example").GetProperty("outside").GetBoolean());
        Assert.False(Assert.Single(destinations, d => d.GetProperty("name").GetString() == "10.20.30.9").GetProperty("outside").GetBoolean());
        // A second computer with its own diver reaches another name of the same company: that company is still one system.
        var second = await EnrolAsync("cipherazzi-windows", "Discovery Windows 2", "WS-DISC-02");
        await DeliverAsync(second, events.Replace("97ea334b2ea954554acccb1db34ac9dc", "a7ea334b2ea954554acccb1db34ac9dc").Replace("files.newco-cdn.example", "mail.newco-cdn.example"), "application/x-ndjson");
        Assert.Equal(["api.newco-cdn.example", "files.newco-cdn.example", "mail.newco-cdn.example"], (await AssetsAsync()).Where(a => a.GetProperty("systemName").GetString() == "newco-cdn.example").Select(a => a.GetProperty("name").GetString()).Order());
        Assert.Single(await DestinationsAsync(), d => d.GetProperty("name").GetString() == "newco-cdn.example");
        Assert.Equal(0, (await reader.GetAsync("east", "/api/v1/observations?matchStatus=unresolved&limit=1&" + CoveFixture.Window)).GetProperty("total").GetInt32());
        // An outside service is not this site's to scan, so it is not counted among its endpoints. The unscanned device is.
        var counted = (await reader.GetAsync("east", "/api/v1/capability?" + CoveFixture.Window)).GetProperty("endpoints").EnumerateArray().Select(e => e.GetProperty("hostname").GetString()).ToList();
        Assert.Contains("10.20.30.9", counted);
        Assert.DoesNotContain("files.newco-cdn.example", counted);

        // A scan then describes the device at that address under its own name. The discovered copy steps aside and
        // its connections move to the scanned device, so the device is listed once.
        var scan = await EnrolAsync("tls-scan", "Discovery scan", "10.20.30.0/24");
        await DeliverAsync(scan, "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"d-1\",\"scanner\":\"COVE TLS scan diver 1\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"10.20.30.0/24\",\"startedAt\":\"2026-12-01T05:00:00Z\",\"hosts\":[" +
            "{\"address\":\"10.20.30.9\",\"hostname\":\"disc-device\",\"endpoints\":[{\"port\":8443,\"observedAt\":\"2026-12-01T05:00:05Z\",\"protocol\":\"TLSv1.3\",\"groupsAccepted\":[\"X25519\"],\"groupsRefused\":[\"X25519MLKEM768\"]}]}]}", "application/json");
        // A range inside one that is already scanned would test the same addresses twice.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind = "tls-scan", name = "Half of it", target = "10.20.30.128/25" }))).StatusCode);
        assets = await AssetsAsync();
        Assert.DoesNotContain(assets, a => a.GetProperty("name").GetString() == "10.20.30.9" && a.GetProperty("retiredAt").ValueKind == JsonValueKind.Null);
        destinations = await DestinationsAsync();
        Assert.DoesNotContain(destinations, d => d.GetProperty("name").GetString() == "10.20.30.9");
        Assert.True(Assert.Single(destinations, d => d.GetProperty("name").GetString() == "disc-device").GetProperty("connections").GetInt32() > 0);
    }

    [Fact]
    public async Task Traffic_is_counted_one_way_and_what_COVE_added_is_labelled_and_can_be_removed()
    {
        var admin = await fx.SignInAsync("demo:admin");
        var all = await fx.SignInAsync("demo:all");
        var host = fx.AnonymousClient().Http;
        var created = await admin.SendAsync(HttpMethod.Post, "east", "/api/v1/divers", Json(new { kind = "cipherazzi-windows", name = "Counting Windows", target = "WS-COUNT-01" }));
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("install").GetProperty("token").GetString()!;
        var key = (await (await host.PostAsync("/divers/enrol", Json(new { token, hostname = "count-host", version = "cipherazzi-windows 1" }))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        var sample = await File.ReadAllTextAsync(Path.Combine(fx.RepoRoot, "src", "Cove.Api", "Divers", "Samples", "cipherazzi.sample.jsonl"));
        var events = sample.Replace("87ea334b2ea954554acccb1db34ac9dc", "c7ea334b2ea954554acccb1db34ac9dc").Replace("payroll.example.test", "shop.countco.example")
            // A day later than the other tests' traffic, so what is removed here does not show up as unmatched in their windows.
            .Replace("17961", "17962");
        const string Window = "from=2026-12-02T00:00:00Z&to=2026-12-03T00:00:00Z";
        var sent = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(events, Encoding.UTF8, "application/x-ndjson")));
        Assert.Equal("succeeded", await admin.WaitAsync("east", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));

        // Every connection carries the one answer about its protection, and the summary counts the same answers.
        var rows = (await all.GetAsync("east", "/api/v1/observations?limit=200&" + Window)).GetProperty("items").EnumerateArray().ToList();
        Assert.All(rows, r => Assert.Contains(r.GetProperty("protection").GetString(), new[] { "quantumSafe", "notQuantumSafe", "unreadable", "notEncrypted", "none" }));
        Assert.All(rows, r => Assert.Equal("outbound", r.GetProperty("direction").GetString()));
        var groups = await all.GetAsync("east", "/api/v1/traffic-groups?" + Window);
        int Of(string part, string kind) => groups.GetProperty(part).GetProperty(kind).GetInt32();
        var safe = (await all.GetAsync("east", "/api/v1/observations?protection=quantumSafe&limit=1&" + Window)).GetProperty("total").GetInt32();
        Assert.True(safe > 0);
        Assert.Equal(safe, Of("own", "quantumSafe") + Of("outside", "quantumSafe") + Of("unmatched", "quantumSafe"));
        Assert.True(Of("outside", "quantumSafe") + Of("outside", "notQuantumSafe") > 0);
        // The days add up to the same figures the headline uses, and each day is a date.
        var days = groups.GetProperty("byDay").EnumerateArray().ToList();
        Assert.Equal(Of("own", "quantumSafe") + Of("outside", "quantumSafe"), days.Sum(d => d.GetProperty("quantumSafe").GetInt32()));
        Assert.Equal(Of("own", "notQuantumSafe") + Of("outside", "notQuantumSafe"), days.Sum(d => d.GetProperty("notQuantumSafe").GetInt32()));
        Assert.All(days, d => Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", d.GetProperty("day").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await all.SendAsync(HttpMethod.Get, "east", "/api/v1/observations?protection=bogus", null)).StatusCode);

        // What COVE added says so, and a person who may decide matches can remove it for good.
        async Task<List<JsonElement>> AssetsAsync() => [.. (await all.GetAsync("east", "/api/v1/assets?limit=500")).GetProperty("items").EnumerateArray()];
        var shop = Assert.Single(await AssetsAsync(), a => a.GetProperty("name").GetString() == "shop.countco.example");
        Assert.True(shop.GetProperty("discovered").GetBoolean());
        var declared = (await AssetsAsync()).First(a => !a.GetProperty("discovered").GetBoolean() && a.GetProperty("retiredAt").ValueKind == JsonValueKind.Null);
        var id = shop.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.SendAsync(HttpMethod.Post, "east", $"/api/v1/assets/{id}/dismiss", Json(new { reason = "not ours" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await all.SendAsync(HttpMethod.Post, "east", $"/api/v1/assets/{id}/dismiss", Json(new { reason = "" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await all.SendAsync(HttpMethod.Post, "east", $"/api/v1/assets/{declared.GetProperty("id").GetString()}/dismiss", Json(new { reason = "try" }))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await all.SendAsync(HttpMethod.Post, "east", $"/api/v1/assets/{id}/dismiss", Json(new { reason = "A test name, not a real service", whole = true }))).StatusCode);
        Assert.DoesNotContain(await AssetsAsync(), a => a.GetProperty("name").GetString() == "shop.countco.example" && a.GetProperty("retiredAt").ValueKind == JsonValueKind.Null);
        // The same traffic again does not bring it back.
        var again = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(events.Replace("c7ea334b", "d7ea334b"), Encoding.UTF8, "application/x-ndjson")));
        Assert.Equal("succeeded", await admin.WaitAsync("east", (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));
        Assert.DoesNotContain(await AssetsAsync(), a => a.GetProperty("name").GetString() == "shop.countco.example" && a.GetProperty("retiredAt").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task A_certificate_alert_fires_for_certificates_inside_its_window_and_only_in_its_site()
    {
        var steward = await fx.SignInAsync("demo:admin");
        var analyst = await fx.SignInAsync("demo:ana.west");
        // Only a role that may write policy adds one, and the days are bounded.
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.SendAsync(HttpMethod.Post, "west", "/api/v1/certificate-alerts", Json(new { name = "x", daysBefore = 30 }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await steward.SendAsync(HttpMethod.Post, "west", "/api/v1/certificate-alerts", Json(new { name = "x", daysBefore = -1 }))).StatusCode);
        // A scan brings one certificate into west, so the alert has something to fire on whatever ran before this test.
        var host = fx.AnonymousClient().Http;
        var made = await steward.SendAsync(HttpMethod.Post, "west", "/api/v1/divers", Json(new { kind = "tls-scan", name = "Alert scan", target = "10.77.0.0/24" }));
        var token = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("install").GetProperty("token").GetString()!;
        var key = (await (await host.PostAsync("/divers/enrol", Json(new { token, hostname = "alert-host", version = "scan 2" }))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        var scanned = await host.SendAsync(AsDiver(HttpMethod.Post, "/divers/deliveries", key, new StringContent(
            "{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"alert-1\",\"scanner\":\"COVE scan diver 2\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"10.77.0.0/24\",\"startedAt\":\"2026-12-01T05:00:00Z\",\"hosts\":[" +
            "{\"address\":\"10.77.0.5\",\"hostname\":\"alerted.example.test\",\"endpoints\":[{\"port\":443,\"observedAt\":\"2026-12-01T05:00:05Z\",\"protocol\":\"TLSv1.3\",\"groupsAccepted\":[\"X25519\"],\"groupsRefused\":[\"X25519MLKEM768\"]," +
            "\"certificate\":{\"sha256\":\"" + new string('e', 64) + "\",\"subject\":\"alerted.example.test\",\"issuer\":\"Example Test CA\",\"notBefore\":\"2026-01-01T00:00:00Z\",\"notAfter\":\"2027-06-01T00:00:00Z\",\"serial\":\"0e\",\"keyAlgorithm\":\"rsaEncryption\",\"keyBits\":2048,\"signatureAlgorithm\":\"sha256WithRSAEncryption\",\"names\":[]}}]}]}",
            Encoding.UTF8, "application/json")));
        Assert.Equal("succeeded", await steward.WaitAsync("west", (await scanned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("import").GetString()!));

        var created = await steward.SendAsync(HttpMethod.Post, "west", "/api/v1/certificate-alerts", Json(new { name = "Everything, ever", daysBefore = 3650 }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var listed = (await analyst.GetAsync("west", "/api/v1/certificate-alerts")).GetProperty("items").EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id);
        var within = (await analyst.GetAsync("west", "/api/v1/certificates?expiringWithinDays=3650")).GetProperty("items").GetArrayLength();
        Assert.Equal(within, listed.GetProperty("firing").GetArrayLength());
        Assert.DoesNotContain((await (await fx.SignInAsync("demo:eli.east")).GetAsync("east", "/api/v1/certificate-alerts")).GetProperty("items").EnumerateArray(), a => a.GetProperty("id").GetGuid() == id);

        // What fires is sent to the operator's address once, and not again on the next pass.
        var bodies = new List<string>();
        using var notifier = new Cove.Worker.Notifier(fx.Factory.Services.GetRequiredService<IServiceScopeFactory>(), new Cove.Domain.Configuration.CoveOptions(), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Cove.Worker.Notifier>.Instance, new Capture(bodies));
        var address = new Uri("https://alerts.example.test/hook");
        var sent = 0;
        for (var pass = 0; pass < 20 && await notifier.TickAsync(address, CancellationToken.None) is > 0 and var n; pass++) sent += n;
        Assert.True(sent >= within && within > 0);
        Assert.Contains(bodies, b => b.Contains("Everything, ever") && b.Contains("\"site\":\"west\""));
        Assert.Equal(0, await notifier.TickAsync(address, CancellationToken.None));
        // Off without an address; plain http only in a demo or in development.
        Assert.Null(Cove.Worker.Notifier.Target(new() { Environment = "Production" }, out var none));
        Assert.Null(none);
        Assert.Null(Cove.Worker.Notifier.Target(new() { Environment = "Production", Notifications = { WebhookUrl = "http://alerts.example.test/hook" } }, out var refused));
        Assert.NotNull(refused);
        Assert.NotNull(Cove.Worker.Notifier.Target(new() { Environment = "Demo", Notifications = { WebhookUrl = "http://alerts.example.test/hook" } }, out _));
        Assert.Null(Cove.Worker.Notifier.Target(new() { Notifications = { WebhookUrl = "file:///etc/passwd" } }, out _));

        Assert.Equal(HttpStatusCode.NotFound, (await steward.SendAsync(HttpMethod.Delete, "east", $"/api/v1/certificate-alerts/{id}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await steward.SendAsync(HttpMethod.Delete, "west", $"/api/v1/certificate-alerts/{id}", null)).StatusCode);
    }

    private sealed class Capture(List<string> bodies) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
