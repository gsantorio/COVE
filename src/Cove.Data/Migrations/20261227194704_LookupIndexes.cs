using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class LookupIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_SourceRecordRevisions_SiteId_SourceInstanceId_RecordKind_Na~",
                table: "SourceRecordRevisions",
                columns: new[] { "SiteId", "SourceInstanceId", "RecordKind", "NativeKey", "ObservedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRecords_ExpiresAt",
                table: "IdempotencyRecords",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_Flows_SiteId_SegmentId",
                table: "Flows",
                columns: new[] { "SiteId", "SegmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_FlowRevisions_SiteId_CertificateSha256",
                table: "FlowRevisions",
                columns: new[] { "SiteId", "CertificateSha256" },
                filter: "\"CertificateSha256\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceFacts_SiteId_FactKind_AssetId",
                table: "EvidenceFacts",
                columns: new[] { "SiteId", "FactKind", "AssetId" });

            migrationBuilder.CreateIndex(
                name: "IX_CertificateUses_SiteId_Hostname_Port_Sha256_ObservedAt",
                table: "CertificateUses",
                columns: new[] { "SiteId", "Hostname", "Port", "Sha256", "ObservedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SourceRecordRevisions_SiteId_SourceInstanceId_RecordKind_Na~",
                table: "SourceRecordRevisions");

            migrationBuilder.DropIndex(
                name: "IX_IdempotencyRecords_ExpiresAt",
                table: "IdempotencyRecords");

            migrationBuilder.DropIndex(
                name: "IX_Flows_SiteId_SegmentId",
                table: "Flows");

            migrationBuilder.DropIndex(
                name: "IX_FlowRevisions_SiteId_CertificateSha256",
                table: "FlowRevisions");

            migrationBuilder.DropIndex(
                name: "IX_EvidenceFacts_SiteId_FactKind_AssetId",
                table: "EvidenceFacts");

            migrationBuilder.DropIndex(
                name: "IX_CertificateUses_SiteId_Hostname_Port_Sha256_ObservedAt",
                table: "CertificateUses");
        }
    }
}
