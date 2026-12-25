using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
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
                type: "int",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.Sql("""
                UPDATE InvoiceDocuments d
                JOIN Attachments a ON a.Id = d.PrimaryAttachmentId
                SET d.DocumentFormat = CASE
                    WHEN LOWER(a.OriginalFileName) LIKE '%.pdf' THEN 0
                    WHEN LOWER(a.OriginalFileName) LIKE '%.ofd' THEN 2
                    WHEN LOWER(a.OriginalFileName) LIKE '%.jpg'
                      OR LOWER(a.OriginalFileName) LIKE '%.jpeg'
                      OR LOWER(a.OriginalFileName) LIKE '%.png' THEN 1
                    ELSE 3
                END;
                """);

            migrationBuilder.AddColumn<string>(
                name: "SellerName",
                table: "InvoiceDocuments",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "ExpenseItems",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "ExpenseItems",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ExpenseDetailDefinitions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    CompanyEntityId = table.Column<int>(type: "int", nullable: false),
                    CategoryCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Key = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DataType = table.Column<int>(type: "int", nullable: false),
                    IsRequired = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    MaxLength = table.Column<int>(type: "int", nullable: true),
                    EffectiveFrom = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    EffectiveTo = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpenseLodgingDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "bigint", nullable: false),
                    CheckInDate = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CheckOutDate = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    NightCount = table.Column<int>(type: "int", nullable: false),
                    City = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HotelName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpenseMealDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "bigint", nullable: false),
                    MealType = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AttendeeCount = table.Column<int>(type: "int", nullable: false),
                    BusinessPurpose = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpenseNoInvoiceExceptions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    ExpenseItemId = table.Column<long>(type: "bigint", nullable: false),
                    ReasonCode = table.Column<int>(type: "int", nullable: false),
                    Explanation = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReviewedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewComment = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpensePrivateCarDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "bigint", nullable: false),
                    Origin = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Destination = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DistanceKm = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    RatePerKm = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    VehiclePlate = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpenseRideHailingDetails",
                columns: table => new
                {
                    ExpenseItemId = table.Column<long>(type: "bigint", nullable: false),
                    PickupLocation = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DropoffLocation = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TripStartedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    TripEndedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DistanceKm = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpenseStandards",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    CompanyEntityId = table.Column<int>(type: "int", nullable: false),
                    CategoryCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Currency = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LimitBasis = table.Column<int>(type: "int", nullable: false),
                    LimitAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    EffectiveTo = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    RuleVersion = table.Column<long>(type: "bigint", nullable: false),
                    CreatedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "InvoiceConfirmationRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    InvoiceDocumentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    DocumentExtractionId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    CandidateInvoiceNumber = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CandidateSellerName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CandidateSellerTaxIdentifier = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CandidateIssueDate = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CandidateGrossAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    ConfirmedInvoiceNumber = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfirmedSellerName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfirmedSellerTaxIdentifier = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfirmedIssueDate = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ConfirmedGrossAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Differences = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfirmedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfirmedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfirmedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "InvoiceDuplicateCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    FirstDocumentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SecondDocumentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RuleCode = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Reasons = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Score = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    DetectorVersion = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FirstDocumentFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SecondDocumentFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Disposition = table.Column<int>(type: "int", nullable: false),
                    ReviewedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewComment = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DetectedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "InvoiceDuplicateDetectionLocks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDuplicateDetectionLocks", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "InvoiceExtractionCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    DocumentExtractionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Field = table.Column<int>(type: "int", nullable: false),
                    RawValue = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    NormalizedValue = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DateValue = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DecimalValue = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    Confidence = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: false),
                    Source = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PageNumber = table.Column<int>(type: "int", nullable: true),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceExtractionCandidates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceExtractionCandidates_DocumentExtractions_DocumentExtr~",
                        column: x => x.DocumentExtractionId,
                        principalTable: "DocumentExtractions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpenseDetailValues",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    ExpenseItemId = table.Column<long>(type: "bigint", nullable: false),
                    DefinitionId = table.Column<long>(type: "bigint", nullable: false),
                    TextValue = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IntegerValue = table.Column<long>(type: "bigint", nullable: true),
                    DecimalValue = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    DateValue = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    BooleanValue = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExpenseStandardEvaluations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    EvaluationBatchId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ExpenseClaimId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ExpenseItemId = table.Column<long>(type: "bigint", nullable: false),
                    ExpenseStandardId = table.Column<long>(type: "bigint", nullable: false),
                    RuleVersion = table.Column<long>(type: "bigint", nullable: false),
                    CategoryCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Currency = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LimitBasis = table.Column<int>(type: "int", nullable: false),
                    UnitCount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    LimitAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    AllowedAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    ActualAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    IsBreach = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ResultMessage = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EvaluatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "InvoiceDuplicateDetectionLocks",
                columns: new[] { "Id", "Revision" },
                values: new object[] { 1, 0L });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItems_ExpenseClaimId_IsDeleted",
                table: "ExpenseItems",
                columns: new[] { "ExpenseClaimId", "IsDeleted" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseDetailDefinitions_CompanyEntityId_CategoryCode_IsActi~",
                table: "ExpenseDetailDefinitions",
                columns: new[] { "CompanyEntityId", "CategoryCode", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseDetailDefinitions_CompanyEntityId_CategoryCode_Key_Ef~",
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
                name: "IX_ExpenseStandards_CompanyEntityId_CategoryCode_Currency_Effec~",
                table: "ExpenseStandards",
                columns: new[] { "CompanyEntityId", "CategoryCode", "Currency", "EffectiveFrom", "RuleVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseStandards_CompanyEntityId_CategoryCode_Currency_IsAct~",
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
