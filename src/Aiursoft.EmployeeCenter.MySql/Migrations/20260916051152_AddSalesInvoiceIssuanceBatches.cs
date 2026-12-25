using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesInvoiceIssuanceBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OperationalRemovalReason",
                table: "InvoiceDocuments",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "OperationallyRemovedAt",
                table: "InvoiceDocuments",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OperationallyRemovedById",
                table: "InvoiceDocuments",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "SalesInvoiceIssuanceBatchId",
                table: "InvoiceDocuments",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedInvoiceAcknowledgedAt",
                table: "InvoiceApplications",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IssuedInvoiceAcknowledgedById",
                table: "InvoiceApplications",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedInvoiceBatchSubmittedAt",
                table: "InvoiceApplications",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IssuedInvoiceBatchSubmittedById",
                table: "InvoiceApplications",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SalesInvoiceIssuanceBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    InvoiceApplicationId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SubmittedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SubmittedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SubmittedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ExpectedGrossAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    RecognizedGrossAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    FailureReason = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FinalizedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesInvoiceIssuanceBatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesInvoiceIssuanceBatches_AspNetUsers_SubmittedById",
                        column: x => x.SubmittedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInvoiceIssuanceBatches_InvoiceApplications_InvoiceAppli~",
                        column: x => x.InvoiceApplicationId,
                        principalTable: "InvoiceApplications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_OperationallyRemovedById",
                table: "InvoiceDocuments",
                column: "OperationallyRemovedById");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_SalesInvoiceIssuanceBatchId_ProcessingStatus",
                table: "InvoiceDocuments",
                columns: new[] { "SalesInvoiceIssuanceBatchId", "ProcessingStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceApplications_ApplicantId_BusinessStatus_IssuedInvoice~",
                table: "InvoiceApplications",
                columns: new[] { "ApplicantId", "BusinessStatus", "IssuedInvoiceAcknowledgedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceApplications_IssuedInvoiceAcknowledgedById",
                table: "InvoiceApplications",
                column: "IssuedInvoiceAcknowledgedById");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceApplications_IssuedInvoiceBatchSubmittedById",
                table: "InvoiceApplications",
                column: "IssuedInvoiceBatchSubmittedById");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceIssuanceBatches_InvoiceApplicationId",
                table: "SalesInvoiceIssuanceBatches",
                column: "InvoiceApplicationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceIssuanceBatches_Status_SubmittedAt",
                table: "SalesInvoiceIssuanceBatches",
                columns: new[] { "Status", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceIssuanceBatches_SubmittedById",
                table: "SalesInvoiceIssuanceBatches",
                column: "SubmittedById");

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceApplications_AspNetUsers_IssuedInvoiceAcknowledgedById",
                table: "InvoiceApplications",
                column: "IssuedInvoiceAcknowledgedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceApplications_AspNetUsers_IssuedInvoiceBatchSubmittedB~",
                table: "InvoiceApplications",
                column: "IssuedInvoiceBatchSubmittedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceDocuments_AspNetUsers_OperationallyRemovedById",
                table: "InvoiceDocuments",
                column: "OperationallyRemovedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceDocuments_SalesInvoiceIssuanceBatches_SalesInvoiceIss~",
                table: "InvoiceDocuments",
                column: "SalesInvoiceIssuanceBatchId",
                principalTable: "SalesInvoiceIssuanceBatches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceApplications_AspNetUsers_IssuedInvoiceAcknowledgedById",
                table: "InvoiceApplications");

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceApplications_AspNetUsers_IssuedInvoiceBatchSubmittedB~",
                table: "InvoiceApplications");

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceDocuments_AspNetUsers_OperationallyRemovedById",
                table: "InvoiceDocuments");

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceDocuments_SalesInvoiceIssuanceBatches_SalesInvoiceIss~",
                table: "InvoiceDocuments");

            migrationBuilder.DropTable(
                name: "SalesInvoiceIssuanceBatches");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_OperationallyRemovedById",
                table: "InvoiceDocuments");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_SalesInvoiceIssuanceBatchId_ProcessingStatus",
                table: "InvoiceDocuments");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceApplications_ApplicantId_BusinessStatus_IssuedInvoice~",
                table: "InvoiceApplications");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceApplications_IssuedInvoiceAcknowledgedById",
                table: "InvoiceApplications");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceApplications_IssuedInvoiceBatchSubmittedById",
                table: "InvoiceApplications");

            migrationBuilder.DropColumn(
                name: "OperationalRemovalReason",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "OperationallyRemovedAt",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "OperationallyRemovedById",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "SalesInvoiceIssuanceBatchId",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "IssuedInvoiceAcknowledgedAt",
                table: "InvoiceApplications");

            migrationBuilder.DropColumn(
                name: "IssuedInvoiceAcknowledgedById",
                table: "InvoiceApplications");

            migrationBuilder.DropColumn(
                name: "IssuedInvoiceBatchSubmittedAt",
                table: "InvoiceApplications");

            migrationBuilder.DropColumn(
                name: "IssuedInvoiceBatchSubmittedById",
                table: "InvoiceApplications");
        }
    }
}
