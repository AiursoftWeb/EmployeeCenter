using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AllowSupersededAssetCandidateReplacements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AssetCandidates_DeliveryAcceptanceId_PurchaseOrderLineId",
                table: "AssetCandidates");

            migrationBuilder.CreateIndex(
                name: "IX_AssetCandidates_DeliveryAcceptanceId_PurchaseOrderLineId_Status",
                table: "AssetCandidates",
                columns: new[] { "DeliveryAcceptanceId", "PurchaseOrderLineId", "Status" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AssetCandidates_DeliveryAcceptanceId_PurchaseOrderLineId_Status",
                table: "AssetCandidates");

            migrationBuilder.CreateIndex(
                name: "IX_AssetCandidates_DeliveryAcceptanceId_PurchaseOrderLineId",
                table: "AssetCandidates",
                columns: new[] { "DeliveryAcceptanceId", "PurchaseOrderLineId" },
                unique: true);
        }
    }
}
