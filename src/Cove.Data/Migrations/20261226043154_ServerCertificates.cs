using System;
using Cove.Data.Security;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class ServerCertificates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CertificatesVersion",
                table: "InstanceState",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "PreviousServerCertificateId",
                table: "InstanceState",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ServerCertificateId",
                table: "InstanceState",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ServerCertificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    KeyFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    KeyProtected = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "C"),
                    RequestPem = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "C"),
                    RequestedNames = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "cove_ci"),
                    CertificatePem = table.Column<string>(type: "text", maxLength: 400, nullable: true, collation: "C"),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "cove_ci"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci"),
                    StoredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerCertificates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TrustedAuthorities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CertificatePem = table.Column<string>(type: "text", maxLength: 400, nullable: false, collation: "C"),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "cove_ci"),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AddedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "cove_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrustedAuthorities", x => x.Id);
                });

            migrationBuilder.UpdateData(
                table: "InstanceState",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "CertificatesVersion", "PreviousServerCertificateId", "ServerCertificateId" },
                values: new object[] { new Guid("00000000-0000-0000-0000-000000000000"), null, null });

            migrationBuilder.CreateIndex(
                name: "IX_InstanceState_PreviousServerCertificateId",
                table: "InstanceState",
                column: "PreviousServerCertificateId");

            migrationBuilder.CreateIndex(
                name: "IX_InstanceState_ServerCertificateId",
                table: "InstanceState",
                column: "ServerCertificateId");

            migrationBuilder.CreateIndex(
                name: "IX_ServerCertificates_KeyFingerprint",
                table: "ServerCertificates",
                column: "KeyFingerprint");

            migrationBuilder.CreateIndex(
                name: "IX_TrustedAuthorities_Fingerprint",
                table: "TrustedAuthorities",
                column: "Fingerprint",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_InstanceState_ServerCertificates_PreviousServerCertificateId",
                table: "InstanceState",
                column: "PreviousServerCertificateId",
                principalTable: "ServerCertificates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InstanceState_ServerCertificates_ServerCertificateId",
                table: "InstanceState",
                column: "ServerCertificateId",
                principalTable: "ServerCertificates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(ServerCertificateSql.Protect);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InstanceState_ServerCertificates_PreviousServerCertificateId",
                table: "InstanceState");

            migrationBuilder.DropForeignKey(
                name: "FK_InstanceState_ServerCertificates_ServerCertificateId",
                table: "InstanceState");

            migrationBuilder.DropTable(
                name: "ServerCertificates");

            migrationBuilder.DropTable(
                name: "TrustedAuthorities");

            migrationBuilder.DropIndex(
                name: "IX_InstanceState_PreviousServerCertificateId",
                table: "InstanceState");

            migrationBuilder.DropIndex(
                name: "IX_InstanceState_ServerCertificateId",
                table: "InstanceState");

            migrationBuilder.DropColumn(
                name: "CertificatesVersion",
                table: "InstanceState");

            migrationBuilder.DropColumn(
                name: "PreviousServerCertificateId",
                table: "InstanceState");

            migrationBuilder.DropColumn(
                name: "ServerCertificateId",
                table: "InstanceState");
        }
    }
}
