using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddExpenseItemProjectOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CostObjectId",
                table: "ExpenseItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE ExpenseItems
                SET CostObjectId = (
                    SELECT allocation.CostObjectId
                    FROM ExpenseCostAllocations AS allocation
                    WHERE allocation.ExpenseItemId = ExpenseItems.Id
                )
                WHERE CostObjectId IS NULL
                  AND (SELECT COUNT(*) FROM ExpenseCostAllocations AS allocation WHERE allocation.ExpenseItemId = ExpenseItems.Id) = 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItems_CostObjectId",
                table: "ExpenseItems",
                column: "CostObjectId");

            migrationBuilder.AddForeignKey(
                name: "FK_ExpenseItems_CostObjects_CostObjectId",
                table: "ExpenseItems",
                column: "CostObjectId",
                principalTable: "CostObjects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ExpenseItems_CostObjects_CostObjectId",
                table: "ExpenseItems");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseItems_CostObjectId",
                table: "ExpenseItems");

            migrationBuilder.DropColumn(
                name: "CostObjectId",
                table: "ExpenseItems");
        }
    }
}
