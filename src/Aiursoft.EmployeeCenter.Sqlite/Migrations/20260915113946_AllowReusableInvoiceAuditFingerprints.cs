using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AllowReusableInvoiceAuditFingerprints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_ConfirmedFileSha256",
                table: "InvoiceDocuments");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_IdentityFingerprint",
                table: "InvoiceDocuments");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_ConfirmedFileSha256",
                table: "InvoiceDocuments",
                column: "ConfirmedFileSha256");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_IdentityFingerprint",
                table: "InvoiceDocuments",
                column: "IdentityFingerprint");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_ConfirmedFileSha256",
                table: "InvoiceDocuments");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_IdentityFingerprint",
                table: "InvoiceDocuments");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_ConfirmedFileSha256",
                table: "InvoiceDocuments",
                column: "ConfirmedFileSha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_IdentityFingerprint",
                table: "InvoiceDocuments",
                column: "IdentityFingerprint",
                unique: true);
        }
    }
}
