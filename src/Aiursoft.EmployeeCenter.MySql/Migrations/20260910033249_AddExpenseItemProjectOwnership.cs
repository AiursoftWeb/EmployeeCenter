using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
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
                type: "int",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE ExpenseItems AS item
                INNER JOIN (
                    SELECT ExpenseItemId, MIN(CostObjectId) AS CostObjectId
                    FROM ExpenseCostAllocations
                    GROUP BY ExpenseItemId
                    HAVING COUNT(*) = 1
                ) AS allocation ON allocation.ExpenseItemId = item.Id
                SET item.CostObjectId = allocation.CostObjectId
                WHERE item.CostObjectId IS NULL;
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
