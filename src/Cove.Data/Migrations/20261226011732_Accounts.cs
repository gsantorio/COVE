using System;
using Cove.Data.Security;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class Accounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RoleBindings_SiteId_SubjectKind_Subject_Role",
                table: "RoleBindings");

            migrationBuilder.AddColumn<string>(
                name: "Provider",
                table: "RoleBindings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "settings",
                collation: "cove_ci");

            migrationBuilder.CreateTable(
                name: "Accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Username = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    Provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true, collation: "cove_ci"),
                    IsRoot = table.Column<bool>(type: "boolean", nullable: false),
                    IsInstanceAdministrator = table.Column<bool>(type: "boolean", nullable: false),
                    Disabled = table.Column<bool>(type: "boolean", nullable: false),
                    SessionStamp = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupsJson = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "cove_ci"),
                    PreferencesJson = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSignInAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Accounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EndedSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EndedSessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InstanceState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    SetupCodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    PasswordSignIn = table.Column<bool>(type: "boolean", nullable: false),
                    RequireTwoStep = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstanceState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SignInProviders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "cove_ci"),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false, collation: "cove_ci"),
                    Preset = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Issuer = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    ClientId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci"),
                    ClientSecret = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true, collation: "cove_ci"),
                    Scopes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, collation: "cove_ci"),
                    GroupsClaim = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    NameClaim = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    EmailClaim = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    HostedDomain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true, collation: "cove_ci"),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignInProviders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SignInWaits",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false, collation: "C"),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Failures = table.Column<int>(type: "integer", nullable: false),
                    WaitUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignInWaits", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "AccountSecrets",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    TemporaryUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TwoStepSecret = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TwoStepPending = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    TwoStepLastStep = table.Column<long>(type: "bigint", nullable: false),
                    RecoveryCodes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountSecrets", x => x.AccountId);
                    table.ForeignKey(
                        name: "FK_AccountSecrets_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "InstanceState",
                columns: new[] { "Id", "PasswordSignIn", "RequireTwoStep", "SetupCodeHash" },
                values: new object[] { 1, true, false, null });

            migrationBuilder.CreateIndex(
                name: "IX_RoleBindings_Providers",
                table: "RoleBindings",
                columns: new[] { "SiteId", "Provider", "SubjectKind", "Subject", "Role" },
                unique: true,
                filter: "\"Provider\" <> 'settings'")
                .Annotation("Relational:Collation", new[] { null, null, null, "C", null });

            migrationBuilder.CreateIndex(
                name: "IX_RoleBindings_Settings",
                table: "RoleBindings",
                columns: new[] { "SiteId", "SubjectKind", "Subject", "Role" },
                unique: true,
                filter: "\"Provider\" = 'settings'");

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_IsRoot",
                table: "Accounts",
                column: "IsRoot",
                unique: true,
                filter: "\"IsRoot\"");

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_Subject",
                table: "Accounts",
                column: "Subject",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_Username",
                table: "Accounts",
                column: "Username",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EndedSessions_Until",
                table: "EndedSessions",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_SignInProviders_Code",
                table: "SignInProviders",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SignInWaits_AccountId",
                table: "SignInWaits",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SignInWaits_LastAt",
                table: "SignInWaits",
                column: "LastAt");

            // Role bindings of 0.2.0 now say that they belong to the provider in the settings file (the column's default). Nothing is taken away.
            migrationBuilder.Sql(InstanceSql.Create);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(InstanceSql.Drop);

            migrationBuilder.DropTable(
                name: "AccountSecrets");

            migrationBuilder.DropTable(
                name: "EndedSessions");

            migrationBuilder.DropTable(
                name: "InstanceState");

            migrationBuilder.DropTable(
                name: "SignInProviders");

            migrationBuilder.DropTable(
                name: "SignInWaits");

            migrationBuilder.DropTable(
                name: "Accounts");

            migrationBuilder.DropIndex(
                name: "IX_RoleBindings_Providers",
                table: "RoleBindings");

            migrationBuilder.DropIndex(
                name: "IX_RoleBindings_Settings",
                table: "RoleBindings");

            migrationBuilder.DropColumn(
                name: "Provider",
                table: "RoleBindings");

            migrationBuilder.CreateIndex(
                name: "IX_RoleBindings_SiteId_SubjectKind_Subject_Role",
                table: "RoleBindings",
                columns: new[] { "SiteId", "SubjectKind", "Subject", "Role" },
                unique: true);
        }
    }
}
