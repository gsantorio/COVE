using System;
using Cove.Data.Security;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class CodeReviewSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LibrariesJson",
                table: "CodeScans",
                type: "text",
                maxLength: 400,
                nullable: false,
                defaultValue: "[]",
                collation: "cove_ci");

            migrationBuilder.AddColumn<string>(
                name: "LibraryListVersion",
                table: "CodeScans",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true,
                collation: "cove_ci");

            migrationBuilder.AddColumn<string>(
                name: "RepositoryKind",
                table: "CodeScans",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true,
                collation: "cove_ci");

            migrationBuilder.AddColumn<string>(
                name: "RepositoryRef",
                table: "CodeScans",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                collation: "cove_ci");

            migrationBuilder.AddColumn<string>(
                name: "RepositoryUrl",
                table: "CodeScans",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true,
                collation: "cove_ci");

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "CodeScans",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "upload",
                collation: "cove_ci");

            migrationBuilder.AddColumn<string>(
                name: "NameKey",
                table: "CodeScans",
                type: "character varying(400)",
                maxLength: 400,
                nullable: false,
                computedColumnSql: "lower(btrim(\"Name\"))",
                stored: true,
                collation: "cove_ci");

            migrationBuilder.CreateTable(
                name: "CodeHosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "cove_ci"),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    BaseUrl = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false, collation: "cove_ci"),
                    TokenProtected = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true, collation: "cove_ci"),
                    TokenEnding = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true, collation: "cove_ci"),
                    ChangedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci"),
                    ChangedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodeHosts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CodeUploadKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    SystemId = table.Column<Guid>(type: "uuid", nullable: true),
                    RepositoryUrl = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true, collation: "cove_ci"),
                    RepositoryKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true, collation: "cove_ci"),
                    KeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    CreatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci"),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodeUploadKeys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CodeUploadKeys_Systems_SystemId",
                        column: x => x.SystemId,
                        principalTable: "Systems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CodeScans_SiteId_NameKey_UploadedAt",
                table: "CodeScans",
                columns: new[] { "SiteId", "NameKey", "UploadedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CodeHosts_SiteId_Name",
                table: "CodeHosts",
                columns: new[] { "SiteId", "Name" },
                unique: true,
                filter: "\"RemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CodeUploadKeys_SiteId_CreatedAt",
                table: "CodeUploadKeys",
                columns: new[] { "SiteId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CodeUploadKeys_SystemId",
                table: "CodeUploadKeys",
                column: "SystemId");

            migrationBuilder.Sql(RowLevelSecuritySql.Protect("CodeHosts", "CodeUploadKeys"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CodeHosts");

            migrationBuilder.DropTable(
                name: "CodeUploadKeys");

            migrationBuilder.DropIndex(
                name: "IX_CodeScans_SiteId_NameKey_UploadedAt",
                table: "CodeScans");

            migrationBuilder.DropColumn(
                name: "NameKey",
                table: "CodeScans");

            migrationBuilder.DropColumn(
                name: "LibrariesJson",
                table: "CodeScans");

            migrationBuilder.DropColumn(
                name: "LibraryListVersion",
                table: "CodeScans");

            migrationBuilder.DropColumn(
                name: "RepositoryKind",
                table: "CodeScans");

            migrationBuilder.DropColumn(
                name: "RepositoryRef",
                table: "CodeScans");

            migrationBuilder.DropColumn(
                name: "RepositoryUrl",
                table: "CodeScans");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "CodeScans");
        }
    }
}
