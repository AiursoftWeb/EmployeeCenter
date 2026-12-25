using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddAdvancedExpenseInvoiceRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DocumentFormat",
                table: "InvoiceDocuments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.Sql("""
                UPDATE InvoiceDocuments
                SET DocumentFormat = CASE
                    WHEN lower((SELECT OriginalFileName FROM Attachments WHERE Attachments.Id = InvoiceDocuments.PrimaryAttachmentId)) LIKE '%.pdf' THEN 0
                    WHEN lower((SELECT OriginalFileName FROM Attachments WHERE Attachments.Id = InvoiceDocuments.PrimaryAttachmentId)) LIKE '%.ofd' THEN 2
                    WHEN lower((SELECT OriginalFileName FROM Attachments WHERE Attachments.Id = InvoiceDocuments.PrimaryAttachmentId)) LIKE '%.jpg'
                      OR lower((SELECT OriginalFileName FROM Attachments WHERE Attachments.Id = InvoiceDocuments.PrimaryAttachmentId)) LIKE '%.jpeg'
                      OR lower((SELECT OriginalFileName FROM Attachments WHERE Attachments.Id = InvoiceDocuments.PrimaryAttachmentId)) LIKE '%.png' THEN 1
                    ELSE 3
                END;
                """);

            migrationBuilder.AddColumn<string>(
                name: "SellerName",
                table: "InvoiceDocuments",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "ExpenseItems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "ExpenseItems",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ExpenseDetailDefinitions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyEntityId = table.Column<int>(type: "INTEGER", nullable: false),
                    CategoryCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Key = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DataType = table.Column<int>(type: "INTEGER", nullable: false),
                    IsRequired = table.Column<bool>(type: "INTEGER", nullable: false),
                    MaxLength = table.Column<int>(type: "INTEGER", nullable: true),
                    EffectiveFrom = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EffectiveTo = table.Column<DateTime>(type: "TEXT", nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseDetailDefinitions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseDetailDefinitions_CompanyEntities_CompanyEntityId",
                        column: x => x.CompanyEntityId,
                        principalTable: "CompanyEntities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseLodgingDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    CheckInDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CheckOutDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    NightCount = table.Column<int>(type: "INTEGER", nullable: false),
                    City = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    HotelName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseLodgingDetails", x => x.ExpenseItemId);
                    table.ForeignKey(
                        name: "FK_ExpenseLodgingDetails_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseMealDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    MealType = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    AttendeeCount = table.Column<int>(type: "INTEGER", nullable: false),
                    BusinessPurpose = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseMealDetails", x => x.ExpenseItemId);
                    table.ForeignKey(
                        name: "FK_ExpenseMealDetails_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseNoInvoiceExceptions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    ReasonCode = table.Column<int>(type: "INTEGER", nullable: false),
                    Explanation = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    RequestedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    RequestedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReviewedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ReviewedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ReviewComment = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseNoInvoiceExceptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseNoInvoiceExceptions_AspNetUsers_RequestedById",
                        column: x => x.RequestedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseNoInvoiceExceptions_AspNetUsers_ReviewedById",
                        column: x => x.ReviewedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExpenseNoInvoiceExceptions_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpensePrivateCarDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    Origin = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Destination = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DistanceKm = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    RatePerKm = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    VehiclePlate = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpensePrivateCarDetails", x => x.ExpenseItemId);
                    table.ForeignKey(
                        name: "FK_ExpensePrivateCarDetails_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseRideHailingDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    PickupLocation = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DropoffLocation = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    TripStartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    TripEndedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DistanceKm = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseRideHailingDetails", x => x.ExpenseItemId);
                    table.ForeignKey(
                        name: "FK_ExpenseRideHailingDetails_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseStandards",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyEntityId = table.Column<int>(type: "INTEGER", nullable: false),
                    CategoryCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    LimitBasis = table.Column<int>(type: "INTEGER", nullable: false),
                    LimitAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    Severity = table.Column<int>(type: "INTEGER", nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EffectiveTo = table.Column<DateTime>(type: "TEXT", nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    RuleVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    CreatedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseStandards", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseStandards_CompanyEntities_CompanyEntityId",
                        column: x => x.CompanyEntityId,
                        principalTable: "CompanyEntities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceConfirmationRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    InvoiceDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocumentExtractionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CandidateInvoiceNumber = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CandidateSellerName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CandidateSellerTaxIdentifier = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CandidateIssueDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CandidateGrossAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    ConfirmedInvoiceNumber = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfirmedSellerName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ConfirmedSellerTaxIdentifier = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfirmedIssueDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConfirmedGrossAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    Differences = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ConfirmedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    ConfirmedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfirmedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceConfirmationRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceConfirmationRecords_InvoiceDocuments_InvoiceDocumentId",
                        column: x => x.InvoiceDocumentId,
                        principalTable: "InvoiceDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceDuplicateCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FirstDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SecondDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RuleCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Reasons = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Score = table.Column<decimal>(type: "TEXT", precision: 5, scale: 4, nullable: false),
                    DetectorVersion = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    FirstDocumentFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SecondDocumentFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Disposition = table.Column<int>(type: "INTEGER", nullable: false),
                    ReviewedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ReviewedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ReviewComment = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    DetectedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDuplicateCandidates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceDuplicateCandidates_AspNetUsers_ReviewedById",
                        column: x => x.ReviewedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_InvoiceDuplicateCandidates_InvoiceDocuments_FirstDocumentId",
                        column: x => x.FirstDocumentId,
                        principalTable: "InvoiceDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDuplicateCandidates_InvoiceDocuments_SecondDocumentId",
                        column: x => x.SecondDocumentId,
                        principalTable: "InvoiceDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceDuplicateDetectionLocks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDuplicateDetectionLocks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceExtractionCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocumentExtractionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Field = table.Column<int>(type: "INTEGER", nullable: false),
                    RawValue = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    NormalizedValue = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    DateValue = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DecimalValue = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    Confidence = table.Column<decimal>(type: "TEXT", precision: 9, scale: 6, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    PageNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceExtractionCandidates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceExtractionCandidates_DocumentExtractions_DocumentExtractionId",
                        column: x => x.DocumentExtractionId,
                        principalTable: "DocumentExtractions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseDetailValues",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    DefinitionId = table.Column<long>(type: "INTEGER", nullable: false),
                    TextValue = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    IntegerValue = table.Column<long>(type: "INTEGER", nullable: true),
                    DecimalValue = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    DateValue = table.Column<DateTime>(type: "TEXT", nullable: true),
                    BooleanValue = table.Column<bool>(type: "INTEGER", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseDetailValues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseDetailValues_ExpenseDetailDefinitions_DefinitionId",
                        column: x => x.DefinitionId,
                        principalTable: "ExpenseDetailDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseDetailValues_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseStandardEvaluations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    EvaluationBatchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExpenseClaimId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpenseStandardId = table.Column<long>(type: "INTEGER", nullable: false),
                    RuleVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    CategoryCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    LimitBasis = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitCount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    LimitAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    AllowedAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    ActualAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    Severity = table.Column<int>(type: "INTEGER", nullable: false),
                    IsBreach = table.Column<bool>(type: "INTEGER", nullable: false),
                    ResultMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    EvaluatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseStandardEvaluations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseStandardEvaluations_ExpenseClaims_ExpenseClaimId",
                        column: x => x.ExpenseClaimId,
                        principalTable: "ExpenseClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseStandardEvaluations_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseStandardEvaluations_ExpenseStandards_ExpenseStandardId",
                        column: x => x.ExpenseStandardId,
                        principalTable: "ExpenseStandards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "InvoiceDuplicateDetectionLocks",
                columns: new[] { "Id", "Revision" },
                values: new object[] { 1, 0L });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItems_ExpenseClaimId_IsDeleted",
                table: "ExpenseItems",
                columns: new[] { "ExpenseClaimId", "IsDeleted" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseDetailDefinitions_CompanyEntityId_CategoryCode_IsActive",
                table: "ExpenseDetailDefinitions",
                columns: new[] { "CompanyEntityId", "CategoryCode", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseDetailDefinitions_CompanyEntityId_CategoryCode_Key_EffectiveFrom",
                table: "ExpenseDetailDefinitions",
                columns: new[] { "CompanyEntityId", "CategoryCode", "Key", "EffectiveFrom" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseDetailValues_DefinitionId",
                table: "ExpenseDetailValues",
                column: "DefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseDetailValues_ExpenseItemId_DefinitionId",
                table: "ExpenseDetailValues",
                columns: new[] { "ExpenseItemId", "DefinitionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseNoInvoiceExceptions_ExpenseItemId",
                table: "ExpenseNoInvoiceExceptions",
                column: "ExpenseItemId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseNoInvoiceExceptions_RequestedById",
                table: "ExpenseNoInvoiceExceptions",
                column: "RequestedById");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseNoInvoiceExceptions_ReviewedById",
                table: "ExpenseNoInvoiceExceptions",
                column: "ReviewedById");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseNoInvoiceExceptions_Status_RequestedAt",
                table: "ExpenseNoInvoiceExceptions",
                columns: new[] { "Status", "RequestedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseStandardEvaluations_ExpenseClaimId_EvaluationBatchId",
                table: "ExpenseStandardEvaluations",
                columns: new[] { "ExpenseClaimId", "EvaluationBatchId" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseStandardEvaluations_ExpenseItemId",
                table: "ExpenseStandardEvaluations",
                column: "ExpenseItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseStandardEvaluations_ExpenseStandardId",
                table: "ExpenseStandardEvaluations",
                column: "ExpenseStandardId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseStandards_CompanyEntityId_CategoryCode_Currency_EffectiveFrom_RuleVersion",
                table: "ExpenseStandards",
                columns: new[] { "CompanyEntityId", "CategoryCode", "Currency", "EffectiveFrom", "RuleVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseStandards_CompanyEntityId_CategoryCode_Currency_IsActive",
                table: "ExpenseStandards",
                columns: new[] { "CompanyEntityId", "CategoryCode", "Currency", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceConfirmationRecords_InvoiceDocumentId_ConfirmedAt",
                table: "InvoiceConfirmationRecords",
                columns: new[] { "InvoiceDocumentId", "ConfirmedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDuplicateCandidates_Disposition_DetectedAt",
                table: "InvoiceDuplicateCandidates",
                columns: new[] { "Disposition", "DetectedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDuplicateCandidates_FirstDocumentId_SecondDocumentId",
                table: "InvoiceDuplicateCandidates",
                columns: new[] { "FirstDocumentId", "SecondDocumentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDuplicateCandidates_ReviewedById",
                table: "InvoiceDuplicateCandidates",
                column: "ReviewedById");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDuplicateCandidates_SecondDocumentId",
                table: "InvoiceDuplicateCandidates",
                column: "SecondDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceExtractionCandidates_DocumentExtractionId_Field",
                table: "InvoiceExtractionCandidates",
                columns: new[] { "DocumentExtractionId", "Field" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExpenseDetailValues");

            migrationBuilder.DropTable(
                name: "ExpenseLodgingDetails");

            migrationBuilder.DropTable(
                name: "ExpenseMealDetails");

            migrationBuilder.DropTable(
                name: "ExpenseNoInvoiceExceptions");

            migrationBuilder.DropTable(
                name: "ExpensePrivateCarDetails");

            migrationBuilder.DropTable(
                name: "ExpenseRideHailingDetails");

            migrationBuilder.DropTable(
                name: "ExpenseStandardEvaluations");

            migrationBuilder.DropTable(
                name: "InvoiceConfirmationRecords");

            migrationBuilder.DropTable(
                name: "InvoiceDuplicateCandidates");

            migrationBuilder.DropTable(
                name: "InvoiceDuplicateDetectionLocks");

            migrationBuilder.DropTable(
                name: "InvoiceExtractionCandidates");

            migrationBuilder.DropTable(
                name: "ExpenseDetailDefinitions");

            migrationBuilder.DropTable(
                name: "ExpenseStandards");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseItems_ExpenseClaimId_IsDeleted",
                table: "ExpenseItems");

            migrationBuilder.DropColumn(
                name: "DocumentFormat",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "SellerName",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "ExpenseItems");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "ExpenseItems");
        }
    }
}
