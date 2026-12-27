using System.Text.Json;
using Cove.Connectors;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Relay;
using Cove.Domain.Vocabulary;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.RelayTests;

/// <summary>Configuration, checkpoints and registration without a database.</summary>
public sealed class RelayConfigurationTests
{
    private const string Valid = """{"server":"sql.example.test","database":"Relay","userName":"cove_relay_reader","passwordSecret":"relay-reader"}""";
    private static readonly RelaySqlServerAdapter Adapter = new();

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static JsonElement With(string name, string value) =>
        Json(Valid.TrimEnd('}') + $",\"{name}\":{value}}}");

    [Fact]
    public void Valid_configuration_encrypts_and_verifies_by_default()
    {
        Assert.Empty(Adapter.ValidateConfig(Json(Valid)));
        var built = new SqlConnectionStringBuilder(RelayConnectionOptions.Parse(Json(Valid)).BuildConnectionString("a;b=c"));
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, built.Encrypt);
        Assert.False(built.TrustServerCertificate);
        Assert.False(built.PersistSecurityInfo);
        Assert.Equal(("a;b=c", "Relay"), (built.Password, built.InitialCatalog));
    }

    [Theory]
    [InlineData("password", "\"SENTINEL\"")]
    [InlineData("connectionString", "\"SENTINEL\"")]
    [InlineData("encrypt", "\"optional\"")]
    [InlineData("commandTimeoutSeconds", "0")]
    [InlineData("overlapRevisions", "\"SENTINEL\"")]
    [InlineData("databaseId", "\"SENTINEL\"")]
    [InlineData("trustServerCertificate", "\"yes\"")]
    public void Unsupported_settings_are_refused_without_being_repeated(string name, string value)
    {
        var issue = Assert.Single(Adapter.ValidateConfig(With(name, value)));
        Assert.Equal(ErrorCodes.InvalidValue, issue.Code);
        Assert.DoesNotContain("SENTINEL", issue.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_settings_are_listed()
    {
        Assert.Equal(["server", "database", "userName", "passwordSecret"], Adapter.ValidateConfig(null).Select(i => i.Field));
        Assert.Equal(["database", "userName", "passwordSecret"], Adapter.ValidateConfig(Json("""{"server":"x"}""")).Select(i => i.Field));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"version":2,"databaseId":"5b0c7e52-1f0e-4d1c-9a57-c0fe00000001","schemaVersion":6,"committed":1,"consistency":"snapshot"}""")]
    [InlineData("""{"version":1,"databaseId":"5b0c7e52-1f0e-4d1c-9a57-c0fe00000001","schemaVersion":6,"committed":1,"consistency":"snapshot","window":{"from":1,"to":2,"full":false,"position":{"table":"other"},"rows":0}}""")]
    [InlineData("""{"version":1,"databaseId":"5b0c7e52-1f0e-4d1c-9a57-c0fe00000001","schemaVersion":6,"committed":1,"consistency":"snapshot","window":{"from":1,"to":2,"full":false,"position":{"table":"connections","revision":2,"key":["x"]},"rows":0}}""")]
    public async Task Unusable_checkpoint_stops_before_connecting(string json)
    {
        var source = new SourceConnection(Json(Valid), (_, _) => throw new InvalidOperationException("No credential is needed yet."));
        var stopped = await Assert.ThrowsAsync<AdapterDocumentException>(() => Adapter.ReadPageAsync(source, new Checkpoint(json), 10, false));
        Assert.Equal(RelayErrorCodes.InvalidCheckpoint, stopped.Code);
    }

    [Fact]
    public void Checkpoint_round_trips()
    {
        var checkpoint = new RelayCheckpoint(1, Guid.NewGuid().ToString(), 6, 4, RelayCheckpoint.Snapshot,
            new RelayWindow(4, 9, false, new RelayPosition("connection_certificates", 7, ["run", "2", "server", "0"]), 12));
        Assert.Equal(checkpoint.ToCheckpoint(), RelayCheckpoint.Parse(checkpoint.ToCheckpoint())!.ToCheckpoint());
    }

    [Fact]
    public void Adapter_is_described_and_registered()
    {
        var services = new ServiceCollection().AddCoveConnectors().AddCoveRelayConnector();
        var registry = new AdapterRegistry(services.Where(s => s.ServiceType == typeof(ISourceAdapter))
            .Select(s => (ISourceAdapter)Activator.CreateInstance(s.ImplementationType!)!));
        Assert.IsType<RelaySqlServerAdapter>(registry.Find("cipherazzi.relay-sqlserver"));
        var descriptor = Adapter.Describe();
        Assert.Equal(["6"], descriptor.SupportedSchemaVersions);
        Assert.Equal("none", descriptor.DeletionSemantics);
        Assert.Equal([EvidenceState.Observed], descriptor.EvidenceStates);
        Assert.DoesNotContain(descriptor.FieldAllowlist, f => f.EndsWith(".der", StringComparison.Ordinal));
    }
}
