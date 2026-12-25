using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations;

[DbContext(typeof(SqliteContext))]
[Migration("20260918101057_AddDeliveryReceiptCompletionDeclaration")]
public partial class AddDeliveryReceiptCompletionDeclaration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(
            name: "IsCompleteReceiptDeclared",
            table: "DeliveryAcceptances",
            type: "INTEGER",
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE \"DeliveryAcceptances\" DROP COLUMN \"IsCompleteReceiptDeclared\";");
}
