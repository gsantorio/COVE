namespace Cove.Domain.Configuration;

/// <summary>Pure configuration validation so the same rules run at startup, in <c>make doctor</c> and in tests.</summary>
public static class CoveOptionsValidator
{
    private static readonly string[] KnownEnvironments = ["Production", "Pilot", "Development", "Demo"];

    public static IReadOnlyList<string> Validate(CoveOptions o)
    {
        var errors = new List<string>();
        if (!KnownEnvironments.Contains(o.Environment, StringComparer.Ordinal))
            errors.Add($"Cove:Environment must be one of {string.Join(", ", KnownEnvironments)}.");

        var guarded = o.Environment is "Production" or "Pilot" || !KnownEnvironments.Contains(o.Environment);
        if (guarded)
        {
            if (o.Demo.SignInEnabled) errors.Add("Cove:Demo:SignInEnabled must be false outside Development and Demo.");
            if (o.Demo.SampleDataEnabled) errors.Add("Cove:Demo:SampleDataEnabled must be false outside Development and Demo.");
            if (!string.IsNullOrEmpty(o.Demo.MachineTokenKeyFile)) errors.Add("Cove:Demo:MachineTokenKeyFile must be unset outside Development and Demo.");
            if (!string.IsNullOrEmpty(o.Demo.FixedClockUtc)) errors.Add("Cove:Demo:FixedClockUtc must be unset outside Development and Demo.");
            // No provider is needed: COVE keeps accounts of its own. One that is set here has to be complete.
            if (!string.IsNullOrWhiteSpace(o.Identity.Authority))
            {
                if (!o.Identity.Authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) errors.Add("Cove:Identity:Authority must use https.");
                if (string.IsNullOrWhiteSpace(o.Identity.ClientId)) errors.Add("Cove:Identity:ClientId is required with Cove:Identity:Authority.");
                if (string.IsNullOrWhiteSpace(o.Identity.Audience)) errors.Add("Cove:Identity:Audience is required with Cove:Identity:Authority.");
            }
            if (o.Identity.SessionKeyRing == "Path" && string.IsNullOrWhiteSpace(o.Identity.SessionKeyRingPath)) errors.Add("Cove:Identity:SessionKeyRingPath is required so sessions survive replica changes, unless Cove:Identity:SessionKeyRing is Database.");
            if (o.Database.ProvisionApplicationLogin) errors.Add("Cove:Database:ProvisionApplicationLogin must be false outside Development and Demo.");
            if (ContainsInlinePassword(o.Database.ConnectionString)) errors.Add("Cove:Database:ConnectionString must not embed a password; use Cove:Database:PasswordFile.");
        }

        if (string.IsNullOrWhiteSpace(o.Database.ConnectionString)) errors.Add("Cove:Database:ConnectionString is required.");

        if (o.Worker.OutboxPollMilliseconds < 1 || o.Worker.MaxDeliveryAttempts < 1) errors.Add("Cove:Worker:OutboxPollMilliseconds and MaxDeliveryAttempts must be positive.");

        if (o.Identity.SessionKeyRing is not ("Path" or "Database")) errors.Add("Cove:Identity:SessionKeyRing must be Path or Database.");
        switch (o.EvidenceStore.Kind)
        {
            case "Directory":
                if (string.IsNullOrWhiteSpace(o.EvidenceStore.DirectoryPath)) errors.Add("Cove:EvidenceStore:DirectoryPath is required for the Directory store.");
                break;
            case "S3":
                if (string.IsNullOrWhiteSpace(o.EvidenceStore.S3Endpoint) || string.IsNullOrWhiteSpace(o.EvidenceStore.S3Bucket))
                    errors.Add("Cove:EvidenceStore:S3Endpoint and S3Bucket are required for the S3 store.");
                if (string.IsNullOrWhiteSpace(o.EvidenceStore.S3AccessKeyFile) || string.IsNullOrWhiteSpace(o.EvidenceStore.S3SecretKeyFile))
                    errors.Add("Cove:EvidenceStore:S3AccessKeyFile and S3SecretKeyFile are required for the S3 store.");
                if (guarded && o.EvidenceStore.S3Endpoint is { } endpoint && !endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    errors.Add("Cove:EvidenceStore:S3Endpoint must use https outside Development and Demo.");
                break;
            case "Database":
                break; // needs nothing but the database
            default:
                errors.Add("Cove:EvidenceStore:Kind must be Directory, S3 or Database.");
                break;
        }

        if (o.Demo.FixedClockUtc is { Length: > 0 } clock && !DateTimeOffset.TryParse(clock, out _))
            errors.Add("Cove:Demo:FixedClockUtc is not a valid timestamp.");
        if (o.Limits.MaxUploadBytes <= 0 || o.Limits.MaxRecordsPerBatch <= 0 || o.Limits.MaxStringLength <= 0 || o.Limits.MaxJsonDepth <= 0 || o.Limits.SignInsPerMinute <= 0)
            errors.Add("Cove:Limits values must be positive.");
        if (o.CodeScan.MaxUploadBytes <= 0 || o.CodeScan.MaxEntries <= 0 || o.CodeScan.MaxUncompressedBytes <= 0 || o.CodeScan.MaxFileBytes <= 0 || o.CodeScan.MaxFindings <= 0 || o.CodeScan.MaxSeconds <= 0)
            errors.Add("Cove:CodeScan values must be positive.");
        // An upload is one block of memory.
        if (o.CodeScan.MaxUploadBytes > 1024L * 1024 * 1024) errors.Add("Cove:CodeScan:MaxUploadBytes must be at most 1 GB.");
        foreach (var (name, days) in new[] { ("StagedUploadDays", o.Retention.StagedUploadDays), ("RejectedRowDays", o.Retention.RejectedRowDays), ("AuditEventDays", o.Retention.AuditEventDays) })
            if (days is < 1 or > 36_500) errors.Add($"Cove:Retention:{name} must be between 1 and 36500 days, or unset to keep the data.");
        // The database refuses to delete younger audit entries (AuditTrailSql), so a shorter period could never work.
        if (o.Retention.AuditEventDays is >= 1 and < 365) errors.Add("Cove:Retention:AuditEventDays must be at least 365 days, or unset to keep the data.");
        return errors;
    }

    /// <summary>Every spelling Npgsql accepts, with or without spaces around the equals sign.</summary>
    private static bool ContainsInlinePassword(string cs) =>
        cs.Split(';').Select(part => part.Split('=')[0].Trim()).Any(key => key.ToUpperInvariant() is "PASSWORD" or "PWD" or "PSW");
}
