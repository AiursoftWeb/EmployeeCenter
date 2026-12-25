using Aiursoft.EmployeeCenter.MySql;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations;

[DbContext(typeof(MySqlContext))]
[Migration("20260918101107_AddDeliveryReceiptCompletionDeclaration")]
public partial class AddDeliveryReceiptCompletionDeclaration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(
            name: "IsCompleteReceiptDeclared",
            table: "DeliveryAcceptances",
            type: "tinyint(1)",
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "IsCompleteReceiptDeclared",
            table: "DeliveryAcceptances");
}
