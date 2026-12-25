using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesInvoiceOcrRegistration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "IssuedInvoiceDocumentId",
                table: "SalesInvoices",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AlterColumn<Guid>(
                name: "ExpenseClaimId",
                table: "InvoiceDocuments",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci",
                oldClrType: typeof(Guid),
                oldType: "char(36)")
                .OldAnnotation("Relational:Collation", "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "InvoiceApplicationId",
                table: "InvoiceDocuments",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_IssuedInvoiceDocumentId",
                table: "SalesInvoices",
                column: "IssuedInvoiceDocumentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_InvoiceApplicationId_ProcessingStatus",
                table: "InvoiceDocuments",
                columns: new[] { "InvoiceApplicationId", "ProcessingStatus" });

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceDocuments_InvoiceApplications_InvoiceApplicationId",
                table: "InvoiceDocuments",
                column: "InvoiceApplicationId",
                principalTable: "InvoiceApplications",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesInvoices_InvoiceDocuments_IssuedInvoiceDocumentId",
                table: "SalesInvoices",
                column: "IssuedInvoiceDocumentId",
                principalTable: "InvoiceDocuments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceDocuments_InvoiceApplications_InvoiceApplicationId",
                table: "InvoiceDocuments");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesInvoices_InvoiceDocuments_IssuedInvoiceDocumentId",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoices_IssuedInvoiceDocumentId",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_InvoiceApplicationId_ProcessingStatus",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "IssuedInvoiceDocumentId",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "InvoiceApplicationId",
                table: "InvoiceDocuments");

            migrationBuilder.AlterColumn<Guid>(
                name: "ExpenseClaimId",
                table: "InvoiceDocuments",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                collation: "ascii_general_ci",
                oldClrType: typeof(Guid),
                oldType: "char(36)",
                oldNullable: true)
                .OldAnnotation("Relational:Collation", "ascii_general_ci");
        }
    }
}
