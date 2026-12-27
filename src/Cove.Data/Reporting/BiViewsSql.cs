namespace Cove.Data.Reporting;

/// <summary>
/// Read-only views for Power BI Report Server (docs/powerbi.md). Each view returns rows only for the site in the
/// session setting <c>cove.site_id</c> and none when no site is set. A view reads its tables with its owner's rights, and the owner can be
/// a superuser, who is outside row-level security. So each view names the site itself. The views carry no secret,
/// no evidence body and no justification or note text. Only the role <see cref="Role"/> is granted anything here.
/// </summary>
public static class BiViewsSql
{
    public const string Schema = "bi";
    public const string Role = "cove_reporting";

    private const string Site = Security.RowLevelSecuritySql.CurrentSite;

    /// <summary>One row per service in the current inventory.</summary>
    public static readonly string Services = $"""
        CREATE OR REPLACE VIEW bi."Services" WITH (security_barrier) AS
        SELECT s."SiteId", site."Code" AS "SiteCode", s."Id" AS "ServiceId", s."Name" AS "ServiceName", y."Name" AS "SystemName", s."BusinessImpact", s."Environment", s."Lifecycle",
            COALESCE(o."OwnerName", o."OwnerReference") AS "OwnerName", o."SupportGroup",
            (SELECT COUNT(*)::int FROM public."ServiceSegments" g WHERE g."SiteId" = s."SiteId" AND g."ServiceId" = s."Id" AND g."RetiredAt" IS NULL) AS "SegmentCount",
            s."FirstKnownAt", s."UpdatedAt"
        FROM public."Services" s
        JOIN public."Sites" site ON site."Id" = s."SiteId"
        LEFT JOIN public."Systems" y ON y."SiteId" = s."SiteId" AND y."Id" = s."SystemId"
        LEFT JOIN LATERAL (SELECT a."OwnerName", a."OwnerReference", a."SupportGroup" FROM public."OwnerAssignments" a
            WHERE a."SiteId" = s."SiteId" AND a."SubjectKind" = 'service' AND a."SubjectId" = s."Id" AND a."Responsibility" = 'service' AND a."KnownAt" <= now() AND (a."EffectiveTo" IS NULL OR a."EffectiveTo" > now())
            ORDER BY a."EffectiveFrom" DESC LIMIT 1) o ON true
        WHERE s."SiteId" = {Site} AND s."RetiredAt" IS NULL;
        """;

    /// <summary>One row per finding, closed ones included.</summary>
    public static readonly string Findings = $"""
        CREATE OR REPLACE VIEW bi."Findings" WITH (security_barrier) AS
        SELECT f."SiteId", site."Code" AS "SiteCode", 'fnd-' || lpad(f."Number"::text, greatest(6, length(f."Number"::text)), '0') AS "FindingId", f."Title", f."Status", f."Status" <> 'verifiedClosed' AS "IsActive",
            f."CurrentResult", f."Purpose", p."Key" AS "PolicyProfile", p."Fictional" AS "FictionalPolicy", f."RuleKey", f."ServiceId", s."Name" AS "ServiceName", g."Name" AS "SegmentName", f."ClientGroup",
            f."FirstDetectedAt", f."LastAssessedAt", f."LastFailureObservedAt", f."ClosedAt", f."ReopenCount"
        FROM public."Findings" f
        JOIN public."Sites" site ON site."Id" = f."SiteId"
        LEFT JOIN public."PolicyProfiles" p ON p."SiteId" = f."SiteId" AND p."Id" = f."ProfileId"
        LEFT JOIN public."Services" s ON s."SiteId" = f."SiteId" AND s."Id" = f."ServiceId"
        LEFT JOIN public."ServiceSegments" g ON g."SiteId" = f."SiteId" AND g."Id" = f."SegmentId"
        WHERE f."SiteId" = {Site};
        """;

    /// <summary>
    /// One row per system and required collection area; a system with no requirement has one row with no area, so no system is dropped.
    /// These are the inputs of the coverage metric. Full, partial, stale and unseen are decided by the query layer, not here.
    /// </summary>
    public static readonly string CoverageInputs = $"""
        CREATE OR REPLACE VIEW bi."CoverageInputs" WITH (security_barrier) AS
        SELECT y."SiteId", site."Code" AS "SiteCode", y."Id" AS "SystemId", y."Name" AS "SystemName", y."SystemClass", y."Criticality",
            EXISTS (SELECT 1 FROM public."ScopeExclusions" e WHERE e."SiteId" = y."SiteId" AND e."SystemId" = y."Id" AND e."Status" IN ('approved', 'expired', 'revoked')
                AND e."DecidedAt" <= now() AND (e."EffectiveFrom" IS NULL OR e."EffectiveFrom" <= now()) AND e."ExpiresAt" > now()) AS "IsExcluded",
            r."Area", r."FreshnessHours",
            CASE r."Area"
                WHEN 'scanner' THEN (SELECT MAX(c."ObservedAt") FROM public."ScanResults" c JOIN public."Assets" a ON a."SiteId" = c."SiteId" AND a."Id" = c."AssetId"
                    WHERE c."SiteId" = y."SiteId" AND a."SystemId" = y."Id" AND a."RetiredAt" IS NULL AND c."RetiredAt" IS NULL AND c."ObservedAt" < now())
                WHEN 'observation' THEN (SELECT MAX(f."ObservedAt") FROM public."Flows" f JOIN public."ServiceSegments" g ON g."SiteId" = f."SiteId" AND g."Id" = f."SegmentId" JOIN public."Services" s ON s."SiteId" = g."SiteId" AND s."Id" = g."ServiceId"
                    WHERE f."SiteId" = y."SiteId" AND s."SystemId" = y."Id" AND s."RetiredAt" IS NULL AND g."RetiredAt" IS NULL AND f."ObservedAt" < now())
            END AS "LatestEvidenceAt"
        FROM public."Systems" y
        JOIN public."Sites" site ON site."Id" = y."SiteId"
        LEFT JOIN LATERAL (SELECT q."Area", MIN(q."FreshnessHours") AS "FreshnessHours" FROM public."CoverageRequirements" q
            WHERE q."SiteId" = y."SiteId" AND (q."SystemClass" IS NULL OR q."SystemClass" = y."SystemClass") AND (q."Criticality" IS NULL OR q."Criticality" = y."Criticality") GROUP BY q."Area") r ON true
        WHERE y."SiteId" = {Site} AND y."RetiredAt" IS NULL;
        """;

    /// <summary>One row per milestone with its track. The earliest date depends on the whole prerequisite graph and is not reproduced here.</summary>
    public static readonly string Milestones = $"""
        CREATE OR REPLACE VIEW bi."Milestones" WITH (security_barrier) AS
        SELECT m."SiteId", site."Code" AS "SiteCode", m."Key" AS "MilestoneKey", m."Title", m."Track", m."ServiceId", s."Name" AS "ServiceName", m."OwnerName", m."TargetDate", m."ForecastDate", m."DurationDays", m."Status", m."CompletedOn",
            (SELECT COUNT(*)::int FROM public."MilestoneLinks" l WHERE l."SiteId" = m."SiteId" AND l."DependentId" = m."Id") AS "PrerequisiteCount"
        FROM public."Milestones" m
        JOIN public."Sites" site ON site."Id" = m."SiteId"
        LEFT JOIN public."Services" s ON s."SiteId" = m."SiteId" AND s."Id" = m."ServiceId"
        WHERE m."SiteId" = {Site};
        """;

    /// <summary>One row per budget line. A shared upgrade's line appears once and names the upgrade, not its consumers.</summary>
    public static readonly string BudgetLines = $"""
        CREATE OR REPLACE VIEW bi."BudgetLines" WITH (security_barrier) AS
        SELECT b."SiteId", site."Code" AS "SiteCode", b."Key" AS "LineKey", b."Period", b."Category", b."Description", b."Hours", b."Rate",
            CAST(CASE b."Category" WHEN 'labour' THEN ROUND(b."Hours" * b."Rate", 2) ELSE b."Amount" END AS numeric(25, 2)) AS "Amount", b."Currency",
            m."Key" AS "MilestoneKey", u."Key" AS "UpgradeKey", b."ServiceId", s."Name" AS "ServiceName", b."WithdrawnAt" IS NOT NULL AS "IsWithdrawn"
        FROM public."BudgetLines" b
        JOIN public."Sites" site ON site."Id" = b."SiteId"
        LEFT JOIN public."Milestones" m ON m."SiteId" = b."SiteId" AND m."Id" = b."MilestoneId"
        LEFT JOIN public."SharedUpgrades" u ON u."SiteId" = b."SiteId" AND u."Id" = b."UpgradeId"
        LEFT JOIN public."Services" s ON s."SiteId" = b."SiteId" AND s."Id" = b."ServiceId"
        WHERE b."SiteId" = {Site};
        """;

    /// <summary>
    /// Flows counted by UTC day, service, segment, key class and completion, each at its newest revision. Flows not matched to a
    /// service are counted in rows with no service, and a flow that no longer counts is left out. No address, host, process or client name appears.
    /// </summary>
    public static readonly string FlowSummary = $"""
        CREATE OR REPLACE VIEW bi."FlowSummary" WITH (security_barrier) AS
        SELECT f."SiteId", site."Code" AS "SiteCode", (r."ObservedAt" AT TIME ZONE 'UTC')::date AS "ObservedOn", f."ServiceId", s."Name" AS "ServiceName", f."SegmentId", g."Name" AS "SegmentName", f."MatchStatus",
            r."Classification" AS "KeyClass", r."HandshakeCompletion", COUNT(*) AS "FlowCount", MAX(r."ObservedAt") AS "LatestObservedAt"
        FROM public."Flows" f
        JOIN public."Sites" site ON site."Id" = f."SiteId"
        CROSS JOIN LATERAL (SELECT v."ObservedAt", v."Classification", v."HandshakeCompletion" FROM public."FlowRevisions" v WHERE v."SiteId" = f."SiteId" AND v."FlowId" = f."Id" ORDER BY v."RevisionOrder" DESC, v."IngestedAt" DESC LIMIT 1) r
        LEFT JOIN public."Services" s ON s."SiteId" = f."SiteId" AND s."Id" = f."ServiceId"
        LEFT JOIN public."ServiceSegments" g ON g."SiteId" = f."SiteId" AND g."Id" = f."SegmentId"
        WHERE f."SiteId" = {Site} AND f."RetiredAt" IS NULL
        GROUP BY f."SiteId", site."Code", (r."ObservedAt" AT TIME ZONE 'UTC')::date, f."ServiceId", s."Name", f."SegmentId", g."Name", f."MatchStatus", r."Classification", r."HandshakeCompletion";
        """;

    /// <summary>View name (without the schema) and definition.</summary>
    public static readonly IReadOnlyList<(string Name, string Definition)> Views =
    [
        ("Services", Services), ("Findings", Findings), ("CoverageInputs", CoverageInputs), ("Milestones", Milestones), ("BudgetLines", BudgetLines), ("FlowSummary", FlowSummary),
    ];

    /// <summary>
    /// Creates the schema, the views and the one grant. Safe to run again, so a later migration that changes a base table can call it to
    /// refresh the views. The role is created only by an identity that may create roles; otherwise an administrator makes it, and
    /// running <see cref="GrantToRole"/> then gives it its right. The role reads through the views and holds no right on any table.
    /// </summary>
    public static string Create => string.Join("\n", [$"CREATE SCHEMA IF NOT EXISTS {Schema};", $"REVOKE ALL ON SCHEMA {Schema} FROM PUBLIC;", .. Views.Select(v => v.Definition), GrantToRole]);

    public const string GrantToRole = """
        DO $$ BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cove_reporting') AND (SELECT rolsuper OR rolcreaterole FROM pg_roles WHERE rolname = current_user) THEN
                BEGIN CREATE ROLE cove_reporting NOLOGIN; EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END;
            END IF;
            IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cove_reporting') THEN
                GRANT USAGE ON SCHEMA bi TO cove_reporting;
                GRANT SELECT ON ALL TABLES IN SCHEMA bi TO cove_reporting;
            END IF;
        END $$;
        """;

    /// <summary>
    /// Removes the views, the schema and with them every right of the role. The role itself stays: roles belong to the whole database
    /// server, and another COVE database on it can use the same one.
    /// </summary>
    public static string Drop => string.Join("\n", [.. Views.Select(v => $"DROP VIEW IF EXISTS {Schema}.\"{v.Name}\";"), $"DROP SCHEMA IF EXISTS {Schema};"]);
}
