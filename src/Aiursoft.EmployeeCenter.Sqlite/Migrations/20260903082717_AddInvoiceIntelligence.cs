using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoiceIntelligence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InvoiceDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExpenseClaimId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PrimaryAttachmentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FileSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ConfirmedFileSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Direction = table.Column<int>(type: "INTEGER", nullable: false),
                    DocumentType = table.Column<int>(type: "INTEGER", nullable: false),
                    ProcessingStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    VerificationStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    DuplicateStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    NormalizationVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    IdentityFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    InvoiceCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    InvoiceNumber = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    SellerTaxIdentifier = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    BuyerTaxIdentifier = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    IssueDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NetAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    TaxAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    GrossAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    ConfirmedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ConfirmedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ConfirmedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    AllocationVersion = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceDocuments_AspNetUsers_ConfirmedById",
                        column: x => x.ConfirmedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_InvoiceDocuments_Attachments_PrimaryAttachmentId",
                        column: x => x.PrimaryAttachmentId,
                        principalTable: "Attachments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDocuments_ExpenseClaims_ExpenseClaimId",
                        column: x => x.ExpenseClaimId,
                        principalTable: "ExpenseClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DocumentExtractions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    InvoiceDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    RawResponseJson = table.Column<string>(type: "TEXT", nullable: false),
                    PlainText = table.Column<string>(type: "TEXT", nullable: true),
                    CandidateJson = table.Column<string>(type: "TEXT", nullable: true),
                    ProcessorVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    AverageConfidence = table.Column<decimal>(type: "TEXT", precision: 9, scale: 6, nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentExtractions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentExtractions_InvoiceDocuments_InvoiceDocumentId",
                        column: x => x.InvoiceDocumentId,
                        principalTable: "InvoiceDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DocumentProcessingJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    InvoiceDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    AttemptCount = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LeaseToken = table.Column<Guid>(type: "TEXT", nullable: true),
                    LeaseExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProcessorVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentProcessingJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentProcessingJobs_InvoiceDocuments_InvoiceDocumentId",
                        column: x => x.InvoiceDocumentId,
                        principalTable: "InvoiceDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceAllocations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InvoiceDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    AllocatedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    AllocatedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ReservedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReleasedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceAllocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceAllocations_AspNetUsers_AllocatedById",
                        column: x => x.AllocatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_InvoiceAllocations_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceAllocations_InvoiceDocuments_InvoiceDocumentId",
                        column: x => x.InvoiceDocumentId,
                        principalTable: "InvoiceDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentExtractions_InvoiceDocumentId_Revision",
                table: "DocumentExtractions",
                columns: new[] { "InvoiceDocumentId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentProcessingJobs_InvoiceDocumentId",
                table: "DocumentProcessingJobs",
                column: "InvoiceDocumentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentProcessingJobs_Status_NextAttemptAt_LeaseExpiresAt",
                table: "DocumentProcessingJobs",
                columns: new[] { "Status", "NextAttemptAt", "LeaseExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAllocations_AllocatedById",
                table: "InvoiceAllocations",
                column: "AllocatedById");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAllocations_ExpenseItemId_Status",
                table: "InvoiceAllocations",
                columns: new[] { "ExpenseItemId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAllocations_InvoiceDocumentId_ExpenseItemId",
                table: "InvoiceAllocations",
                columns: new[] { "InvoiceDocumentId", "ExpenseItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_ConfirmedById",
                table: "InvoiceDocuments",
                column: "ConfirmedById");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_ConfirmedFileSha256",
                table: "InvoiceDocuments",
                column: "ConfirmedFileSha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_ExpenseClaimId_ProcessingStatus",
                table: "InvoiceDocuments",
                columns: new[] { "ExpenseClaimId", "ProcessingStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_FileSha256",
                table: "InvoiceDocuments",
                column: "FileSha256");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_IdentityFingerprint",
                table: "InvoiceDocuments",
                column: "IdentityFingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_PrimaryAttachmentId",
                table: "InvoiceDocuments",
                column: "PrimaryAttachmentId",
                unique: true);

            migrationBuilder.Sql("""
                CREATE TRIGGER TR_DocumentExtractions_NoUpdate
                BEFORE UPDATE ON DocumentExtractions
                BEGIN
                    SELECT RAISE(ABORT, 'Document extractions are append-only');
                END;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER TR_DocumentExtractions_NoDelete
                BEFORE DELETE ON DocumentExtractions
                BEGIN
                    SELECT RAISE(ABORT, 'Document extractions are append-only');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_DocumentExtractions_NoUpdate;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_DocumentExtractions_NoDelete;");

            migrationBuilder.DropTable(
                name: "DocumentExtractions");

            migrationBuilder.DropTable(
                name: "DocumentProcessingJobs");

            migrationBuilder.DropTable(
                name: "InvoiceAllocations");

            migrationBuilder.DropTable(
                name: "InvoiceDocuments");
        }
    }
}
