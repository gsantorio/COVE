namespace Cove.Data.Security;

/// <summary>
/// The application role <c>cove_app</c>: data access only. It owns nothing, may create nothing and cannot change a policy.
/// </summary>
public static class ApplicationRoleSql
{
    public const string Role = "cove_app";

    /// <summary>Where the roles were made by an administrator, the migration identity needs no right to create one.</summary>
    public const string CreateRole = """
        DO $$ BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cove_app') THEN CREATE ROLE cove_app NOLOGIN; END IF;
        EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; -- another database of this server created it at the same moment
        END $$;
        """;

    /// <summary>The last two lines give tables and sequences of later migrations the same rights.</summary>
    public const string Grant = """
        REVOKE CREATE ON SCHEMA public FROM PUBLIC;
        GRANT USAGE ON SCHEMA public TO cove_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO cove_app;
        GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO cove_app;
        REVOKE INSERT, UPDATE, DELETE ON public."__EFMigrationsHistory" FROM cove_app;
        ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cove_app;
        ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO cove_app;
        """;
}
