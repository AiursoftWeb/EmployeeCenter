using Aiursoft.EmployeeCenter.MySql;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations;

[DbContext(typeof(MySqlContext))]
[Migration("20260918094607_AddPhysicalDeliveryAcceptanceWorkflow")]
public partial class AddPhysicalDeliveryAcceptanceWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<decimal>(name: "ReceivedQuantity", table: "DeliveryAcceptanceLines", type: "decimal(19,6)", precision: 19, scale: 6, nullable: false, defaultValue: 0m);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "ReceivedQuantity", table: "DeliveryAcceptanceLines");
}
