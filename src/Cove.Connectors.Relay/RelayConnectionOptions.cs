using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Parsing;
using Cove.Domain.Vocabulary;
using Microsoft.Data.SqlClient;

namespace Cove.Connectors.Relay;

/// <summary>Non-secret connection settings. The password is only ever named here, never carried.</summary>
internal sealed record RelayConnectionOptions
{
    public const int DefaultOverlapRevisions = 64;

    private static readonly string[] Settings =
    [
        "server", "database", "userName", "passwordSecret", "encrypt", "trustServerCertificate", "hostNameInCertificate",
        "connectTimeoutSeconds", "commandTimeoutSeconds", "overlapRevisions", "databaseId",
    ];
    private static readonly string[] Required = ["server", "database", "userName", "passwordSecret"];

    public required string Server { get; init; }
    public required string Database { get; init; }
    public required string UserName { get; init; }
    /// <summary>Name of the credential the host resolves.</summary>
    public required string PasswordSecret { get; init; }
    public bool StrictEncryption { get; init; }
    public bool TrustServerCertificate { get; init; }
    public string? HostNameInCertificate { get; init; }
    public int ConnectTimeoutSeconds { get; init; } = 15;
    public int CommandTimeoutSeconds { get; init; } = 60;
    /// <summary>Revisions re-read at the start of a window when the database refuses snapshot isolation.</summary>
    public int OverlapRevisions { get; init; } = DefaultOverlapRevisions;
    /// <summary>Optional pin: the central database this source is registered for.</summary>
    public Guid? DatabaseId { get; init; }

    public static IReadOnlyList<ConfigIssue> Validate(JsonElement? config)
    {
        var issues = ConfigCheck.Object(config, Settings, Check).ToList();
        if (config is { ValueKind: JsonValueKind.Object } root)
            issues.AddRange(Required.Where(name => !root.TryGetProperty(name, out _)).Select(Missing));
        else if (issues.Count == 0)
            issues.AddRange(Required.Select(Missing));
        return issues;
    }

    public static RelayConnectionOptions Parse(JsonElement config)
    {
        if (Validate(config) is [var issue, ..])
            throw new AdapterDocumentException(RelayErrorCodes.InvalidConfiguration, $"Relay source setting '{issue.Field}' is not usable. {issue.SafeMessage}");
        return new RelayConnectionOptions
        {
            Server = Text("server")!,
            Database = Text("database")!,
            UserName = Text("userName")!,
            PasswordSecret = Text("passwordSecret")!,
            StrictEncryption = Text("encrypt") == "strict",
            TrustServerCertificate = config.TryGetProperty("trustServerCertificate", out var trust) && trust.GetBoolean(),
            HostNameInCertificate = Text("hostNameInCertificate"),
            ConnectTimeoutSeconds = Number("connectTimeoutSeconds") ?? 15,
            CommandTimeoutSeconds = Number("commandTimeoutSeconds") ?? 60,
            OverlapRevisions = Number("overlapRevisions") ?? DefaultOverlapRevisions,
            DatabaseId = Text("databaseId") is { } id ? Guid.Parse(id) : null,
        };

        string? Text(string name) => config.TryGetProperty(name, out var value) ? value.GetString() : null;
        int? Number(string name) => config.TryGetProperty(name, out var value) ? value.GetInt32() : null;
    }

    public string BuildConnectionString(string password)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = Server,
            InitialCatalog = Database,
            UserID = UserName,
            Password = password,
            PersistSecurityInfo = false,
            Encrypt = StrictEncryption ? SqlConnectionEncryptOption.Strict : SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = TrustServerCertificate,
            ConnectTimeout = ConnectTimeoutSeconds,
            CommandTimeout = CommandTimeoutSeconds,
            ApplicationName = "COVE Relay reader",
        };
        if (HostNameInCertificate is not null) builder.HostNameInCertificate = HostNameInCertificate;
        return builder.ConnectionString;
    }

    private static ConfigIssue Missing(string name) => new(name, ErrorCodes.MissingField, "This setting is required.");

    private static ConfigIssue? Check(string name, JsonElement value) => name switch
    {
        "trustServerCertificate" => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : Invalid(name, "Use true or false."),
        "connectTimeoutSeconds" => Range(name, value, 1, 120),
        "commandTimeoutSeconds" => Range(name, value, 1, 600),
        "overlapRevisions" => Range(name, value, 1, 100_000),
        "encrypt" => IsText(value) && value.GetString() is "mandatory" or "strict" ? null : Invalid(name, "Use \"mandatory\" or \"strict\". Unencrypted connections are not supported."),
        "databaseId" => IsText(value) && Guid.TryParse(value.GetString(), out _) ? null : Invalid(name, "Use the database_id of the Relay database."),
        _ => IsText(value) ? null : Invalid(name, "Use plain text of at most 256 characters."),
    };

    private static ConfigIssue Invalid(string name, string message) => new(name, ErrorCodes.InvalidValue, message);
    private static bool IsText(JsonElement value) => value.ValueKind == JsonValueKind.String &&
        value.GetString() is { Length: > 0 and <= 256 } text && !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);
    private static ConfigIssue? Range(string name, JsonElement value, int min, int max) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max
            ? null : Invalid(name, $"Use a whole number from {min} to {max}.");
}
