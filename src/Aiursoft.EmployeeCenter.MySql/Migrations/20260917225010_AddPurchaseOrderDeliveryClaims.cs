using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations;

public partial class AddPurchaseOrderDeliveryClaims : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PurchaseOrderDeliveryClaims",
            columns: table => new
            {
                PurchaseOrderLineId = table.Column<long>(type: "bigint", nullable: false),
                HeldDeliveryAcceptanceId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                ClaimedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                ClaimedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                ClaimedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                ReleasedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                ReleasedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                ReleasedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                ReleaseReason = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                Version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PurchaseOrderDeliveryClaims", x => x.PurchaseOrderLineId);
                table.ForeignKey("FK_PurchaseOrderDeliveryClaims_DeliveryAcceptances_HeldDeliveryAcceptanceId", x => x.HeldDeliveryAcceptanceId, "DeliveryAcceptances", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_PurchaseOrderDeliveryClaims_PurchaseOrderLines_PurchaseOrderLineId", x => x.PurchaseOrderLineId, "PurchaseOrderLines", "Id", onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.CreateIndex(
            name: "IX_PurchaseOrderDeliveryClaims_HeldDeliveryAcceptanceId",
            table: "PurchaseOrderDeliveryClaims",
            column: "HeldDeliveryAcceptanceId");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "PurchaseOrderDeliveryClaims");
}
