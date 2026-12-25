using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddExpenseInvoiceValidationIssues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExpenseInvoiceValidationIssues",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseClaimId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: true),
                    InvoiceDocumentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    FailureCode = table.Column<int>(type: "INTEGER", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ExpectedAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    RecognizedAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    DetectedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseInvoiceValidationIssues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseInvoiceValidationIssues_ExpenseClaims_ExpenseClaimId",
                        column: x => x.ExpenseClaimId,
                        principalTable: "ExpenseClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExpenseInvoiceValidationIssues_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExpenseInvoiceValidationIssues_InvoiceDocuments_InvoiceDocumentId",
                        column: x => x.InvoiceDocumentId,
                        principalTable: "InvoiceDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseInvoiceValidationIssues_ExpenseClaimId_DetectedAt",
                table: "ExpenseInvoiceValidationIssues",
                columns: new[] { "ExpenseClaimId", "DetectedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseInvoiceValidationIssues_ExpenseItemId",
                table: "ExpenseInvoiceValidationIssues",
                column: "ExpenseItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseInvoiceValidationIssues_InvoiceDocumentId",
                table: "ExpenseInvoiceValidationIssues",
                column: "InvoiceDocumentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExpenseInvoiceValidationIssues");
        }
    }
}
