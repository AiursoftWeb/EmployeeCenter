using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class RequireIssuedSalesInvoiceEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "IssuedInvoiceAttachmentId",
                table: "SalesInvoices",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_IssuedInvoiceAttachmentId",
                table: "SalesInvoices",
                column: "IssuedInvoiceAttachmentId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesInvoices_Attachments_IssuedInvoiceAttachmentId",
                table: "SalesInvoices",
                column: "IssuedInvoiceAttachmentId",
                principalTable: "Attachments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SalesInvoices_Attachments_IssuedInvoiceAttachmentId",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoices_IssuedInvoiceAttachmentId",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "IssuedInvoiceAttachmentId",
                table: "SalesInvoices");
        }
    }
}
