using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Cove.Data.Pipeline;

namespace Cove.UnitTests;

public sealed class ConnectionSettingsTests
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    /// <summary>What reviewers typed, and what else a person pastes there. None of it may come back in the message.</summary>
    [Theory]
    [InlineData("passwordSecret", "Not a name: Winter2026!")]
    [InlineData("passwordSecret", "p@ssword")]
    [InlineData("passwordSecret", "../../etc/passwd")]
    [InlineData("accessKeyRef", "accesskey=0123")]
    [InlineData("server", "Server=relay.example.test;Password=Winter2026")]
    [InlineData("server", "relay.example.test;pwd")]
    [InlineData("server", "relay-Password-Winter2026")]
    [InlineData("server", "relaypwdWinter2026")]
    [InlineData("server", "sa:Winter2026@relay.example.test")]
    [InlineData("baseUrl", "https://reader:Winter2026@sc.example.test")]
    [InlineData("baseUrl", "https://sc.example.test/?token=Winter2026")]
    [InlineData("userName", "cove_reader;Password=Winter2026")]
    [InlineData("database", "relay; pwd : Winter2026")]
    [InlineData("password", "Winter2026")]
    [InlineData("Winter2026password", "x")]
    public void A_credential_in_the_settings_is_refused_and_not_repeated(string name, string value)
    {
        var problem = ConnectionSettings.Problem(Json(new Dictionary<string, string> { [name] = value }));
        Assert.Equal("secret_in_configuration", problem?.Code);
        Assert.DoesNotContain("Winter2026", problem?.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, problem?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Real_settings_pass_and_their_references_are_listed()
    {
        var relay = Json(new { server = @"tcp:relay-sql.example.test\CIPHER,1433", database = "Cipherazzi Relay", userName = @"WEST\cove_reader", passwordSecret = "relay-reader-password", encrypt = "mandatory", overlapRevisions = 64 });
        var scanner = Json(new { baseUrl = "https://sc.example.test:8443/", repositoryIds = new[] { 1, 4 }, accessKeyRef = "tenable-access", secretKeyRef = "tenable-secret" });
        Assert.Null(ConnectionSettings.Problem(relay));
        Assert.Null(ConnectionSettings.Problem(scanner));
        Assert.Equal(["relay-reader-password"], ConnectionSettings.References(relay));
        Assert.Equal(["tenable-access", "tenable-secret"], ConnectionSettings.References(scanner));
    }

    [Fact]
    public void A_credential_an_earlier_release_stored_is_not_shown()
    {
        var shown = ConnectionSettings.ForReading("""{"server":"relay.example.test;Password=Winter2026","database":"relay","passwordSecret":"Winter 2026!","overlapRevisions":64}""");
        Assert.Equal(ConnectionSettings.Hidden, shown.GetProperty("server").GetString());
        Assert.Equal(ConnectionSettings.Hidden, shown.GetProperty("passwordSecret").GetString());
        Assert.Equal(("relay", 64), (shown.GetProperty("database").GetString(), shown.GetProperty("overlapRevisions").GetInt32()));
    }

    [Fact]
    public async Task The_address_is_tried_without_a_credential()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.True(await ConnectionSettings.AnswersAsync(Json(new { server = $"127.0.0.1,{port}" }), default));
        Assert.True(await ConnectionSettings.AnswersAsync(Json(new { baseUrl = $"https://127.0.0.1:{port}" }), default));
        listener.Stop();
        Assert.False(await ConnectionSettings.AnswersAsync(Json(new { server = $"127.0.0.1,{port}" }), default));
        // A named instance has no one port to try, so nothing is claimed about it.
        Assert.Null(await ConnectionSettings.AnswersAsync(Json(new { server = @"127.0.0.1\RELAY" }), default));
        Assert.Null(await ConnectionSettings.AnswersAsync(Json(new { }), default));
    }
}

public sealed class FileSourceTests
{
    private static string Write(string document)
    {
        var bytes = Encoding.UTF8.GetBytes(document);
        return FileSource.Read(bytes, 32) is { } declared ? Encoding.UTF8.GetString(FileSource.Write(bytes, declared, "templates_vpn-1a2b")) : "unchanged";
    }

    [Theory]
    [InlineData("""{"schema":"s","sourceId":"west-lab","records":[{"sourceId":"x"}]}""", """{"schema":"s","sourceId":"templates_vpn-1a2b","records":[{"sourceId":"x"}]}""")]
    [InlineData("""{ "sourceId" : null, "schema":"s"}""", """{ "sourceId" : "templates_vpn-1a2b", "schema":"s"}""")]
    [InlineData("""{"schema":"s","records":[{"sourceId":"x"}]}""", """{"sourceId":"templates_vpn-1a2b","schema":"s","records":[{"sourceId":"x"}]}""")]
    [InlineData("\uFEFF{\"schema\":\"é\",\"sourceId\":\"a\"}", "\uFEFF{\"schema\":\"é\",\"sourceId\":\"templates_vpn-1a2b\"}")]
    // Not something to repair: the adapter says what is wrong with these.
    [InlineData("""{"sourceId":7}""", "unchanged")]
    [InlineData("""{"schema":"s","records":[""", "unchanged")]
    [InlineData("{}", "unchanged")]
    [InlineData("[]", "unchanged")]
    [InlineData("kind,subjectKey", "unchanged")]
    public void Only_the_top_level_code_is_replaced(string document, string expected) => Assert.Equal(expected, Write(document));
}
