using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations;

[DbContext(typeof(SqliteContext))]
[Migration("20260918094557_AddPhysicalDeliveryAcceptanceWorkflow")]
public partial class AddPhysicalDeliveryAcceptanceWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<decimal>(name: "ReceivedQuantity", table: "DeliveryAcceptanceLines", type: "TEXT", precision: 19, scale: 6, nullable: false, defaultValue: 0m);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "ReceivedQuantity", table: "DeliveryAcceptanceLines");
}
