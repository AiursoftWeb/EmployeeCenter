using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddAssetCandidates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AssetCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    DeliveryAcceptanceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcceptanceNo = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    PurchaseOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PurchaseOrderNo = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    PurchaseOrderLineId = table.Column<long>(type: "INTEGER", nullable: false),
                    PurchaseOrderLineSequence = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Specification = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    BuyerCompanyName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SupplierName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    AcceptedAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    AcceptedQuantity = table.Column<decimal>(type: "TEXT", precision: 19, scale: 6, nullable: true),
                    AcceptedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ResolutionReason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    ResolvedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ResolvedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetCandidates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssetCandidates_DeliveryAcceptanceId_PurchaseOrderLineId",
                table: "AssetCandidates",
                columns: new[] { "DeliveryAcceptanceId", "PurchaseOrderLineId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AssetCandidates_Status_CreatedAt",
                table: "AssetCandidates",
                columns: new[] { "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssetCandidates");
        }
    }
}
