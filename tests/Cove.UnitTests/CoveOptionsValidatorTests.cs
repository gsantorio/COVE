using Cove.Domain.Configuration;

namespace Cove.UnitTests;

public class CoveOptionsValidatorTests
{
    private static CoveOptions Valid(string env) => new()
    {
        Environment = env,
        Database = { ConnectionString = "Host=db;Database=cove;Username=cove_service", PasswordFile = "/run/secrets/db" },
        EvidenceStore = { Kind = "Directory", DirectoryPath = "/var/lib/cove/evidence" },
        Identity = { Authority = "https://idp.example.test", ClientId = "cove", Audience = "cove-api", SessionKeyRingPath = "/var/lib/cove/keys" },
    };

    [Fact]
    public void Production_configuration_without_demo_features_is_valid() =>
        Assert.Empty(CoveOptionsValidator.Validate(Valid("Production")));

    [Theory]
    [InlineData("Production")]
    [InlineData("Pilot")]
    public void Demo_sign_in_sample_data_and_bootstrap_key_are_rejected_in_guarded_environments(string env)
    {
        var o = Valid(env);
        o.Demo.SignInEnabled = true; o.Demo.SampleDataEnabled = true; o.Demo.MachineTokenKeyFile = "/k"; o.Demo.FixedClockUtc = "2026-12-01T00:00:00Z";
        var errors = CoveOptionsValidator.Validate(o);
        Assert.Contains(errors, e => e.Contains("SignInEnabled"));
        Assert.Contains(errors, e => e.Contains("SampleDataEnabled"));
        Assert.Contains(errors, e => e.Contains("MachineTokenKeyFile"));
        Assert.Contains(errors, e => e.Contains("FixedClockUtc"));
    }

    [Fact]
    public void Unknown_environment_is_treated_as_guarded()
    {
        var o = Valid("Prod"); o.Demo.SignInEnabled = true;
        var errors = CoveOptionsValidator.Validate(o);
        Assert.Contains(errors, e => e.Contains("Cove:Environment"));
        Assert.Contains(errors, e => e.Contains("SignInEnabled"));
    }

    [Theory]
    [InlineData("Password=x")]
    [InlineData("password = x")]
    [InlineData("PWD=x")]
    [InlineData("Psw=x")]
    public void Production_rejects_inline_database_password_and_plain_http_issuer(string password)
    {
        var o = Valid("Production");
        o.Database.ConnectionString += ";" + password; o.Identity.Authority = "http://idp.example.test";
        var errors = CoveOptionsValidator.Validate(o);
        Assert.Contains(errors, e => e.Contains("PasswordFile"));
        Assert.Contains(errors, e => e.Contains("https"));
    }

    [Fact]
    public void Demo_environment_allows_demo_sign_in_without_an_issuer()
    {
        var o = Valid("Demo"); o.Identity = new(); o.Demo.SignInEnabled = true; o.Demo.SampleDataEnabled = true;
        Assert.Empty(CoveOptionsValidator.Validate(o));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Production_needs_no_identity_provider(string? authority)
    {
        var o = Valid("Production"); o.Identity = new() { Authority = authority, SessionKeyRingPath = "/var/lib/cove/keys" };
        Assert.Empty(CoveOptionsValidator.Validate(o));
        // One that is set has to be complete, and sessions have to survive a restart.
        o.Identity = new() { Authority = "https://idp.example.test" };
        var errors = CoveOptionsValidator.Validate(o);
        Assert.Contains(errors, e => e.Contains("ClientId"));
        Assert.Contains(errors, e => e.Contains("Audience"));
        Assert.Contains(errors, e => e.Contains("SessionKeyRingPath"));
    }

    [Fact]
    public void Sample_accounts_need_the_sample_data()
    {
        var o = Valid("Demo"); o.Demo.SignInEnabled = true;
        Assert.False(o.Demo.Accounts);
        o.Demo.SampleDataEnabled = true;
        Assert.True(o.Demo.Accounts);
    }

    [Fact]
    public void Missing_stores_are_reported()
    {
        var o = Valid("Demo"); o.Database.ConnectionString = ""; o.EvidenceStore.DirectoryPath = null;
        Assert.Equal(2, CoveOptionsValidator.Validate(o).Count);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(36_501, false)]
    [InlineData(364, false)]
    [InlineData(365, true)]
    [InlineData(null, true)]
    public void Audit_retention_is_a_year_or_more_or_unset(int? days, bool valid)
    {
        var o = Valid("Production");
        o.Retention.AuditEventDays = days;
        Assert.Equal(valid, !CoveOptionsValidator.Validate(o).Any(e => e.Contains("Cove:Retention:AuditEventDays")));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Demo")]
    public void Files_in_the_database_need_no_other_setting_and_may_keep_the_folder_they_came_from(string env)
    {
        var o = Valid(env);
        (o.EvidenceStore.Kind, o.EvidenceStore.DirectoryPath) = ("Database", null);
        (o.Identity.SessionKeyRing, o.Identity.SessionKeyRingPath) = ("Database", null);
        Assert.Empty(CoveOptionsValidator.Validate(o));
        (o.EvidenceStore.DirectoryPath, o.Identity.SessionKeyRingPath) = ("/var/lib/cove/evidence", "/var/lib/cove/keys");
        Assert.Empty(CoveOptionsValidator.Validate(o));
    }

    [Theory]
    [InlineData("database")]
    [InlineData("Postgres")]
    [InlineData("")]
    public void A_kind_of_evidence_store_that_does_not_exist_is_refused_by_name(string kind)
    {
        var o = Valid("Production"); o.EvidenceStore.Kind = kind;
        Assert.Equal("Cove:EvidenceStore:Kind must be Directory, S3 or Database.", Assert.Single(CoveOptionsValidator.Validate(o)));
    }

    [Fact]
    public void The_folder_is_still_required_where_files_are_kept_in_one()
    {
        var o = Valid("Production"); o.EvidenceStore.DirectoryPath = null;
        Assert.Contains("DirectoryPath", Assert.Single(CoveOptionsValidator.Validate(o)), StringComparison.Ordinal);
    }
}
