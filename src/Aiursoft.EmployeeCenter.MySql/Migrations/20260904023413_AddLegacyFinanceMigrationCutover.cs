using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddLegacyFinanceMigrationCutover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LegacyId",
                table: "Receivables",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacyMigrationMetadataJson",
                table: "Receivables",
                type: "varchar(4000)",
                maxLength: 4000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacySource",
                table: "Receivables",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacyId",
                table: "Receipts",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacyMigrationMetadataJson",
                table: "Receipts",
                type: "varchar(4000)",
                maxLength: 4000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacySource",
                table: "Receipts",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacyId",
                table: "ExpenseClaims",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacyMigrationMetadataJson",
                table: "ExpenseClaims",
                type: "varchar(4000)",
                maxLength: 4000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LegacySource",
                table: "ExpenseClaims",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "LegacyAttachmentRegistrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SourceSystem = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceType = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LegacyId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceField = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourcePathHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FileSha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FileSize = table.Column<long>(type: "bigint", nullable: false),
                    AttachmentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyAttachmentRegistrations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegacyAttachmentRegistrations_Attachments_AttachmentId",
                        column: x => x.AttachmentId,
                        principalTable: "Attachments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "LegacyMigrationBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SourceKind = table.Column<int>(type: "int", nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Cursor = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProcessedCount = table.Column<int>(type: "int", nullable: false),
                    SucceededCount = table.Column<int>(type: "int", nullable: false),
                    SkippedCount = table.Column<int>(type: "int", nullable: false),
                    FailedCount = table.Column<int>(type: "int", nullable: false),
                    WarningCount = table.Column<int>(type: "int", nullable: false),
                    OperatorId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OperatorDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MappingVersion = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfigHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EvidenceConfigHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SafeConfigSummaryJson = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReconciliationJson = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyMigrationBatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegacyMigrationBatches_AspNetUsers_OperatorId",
                        column: x => x.OperatorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "LegacyMigrationRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BatchId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SourceSystem = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceType = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LegacyId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TargetType = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TargetId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceFingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MappingVersion = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConfigHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SuccessfulIdentity = table.Column<string>(type: "varchar(350)", maxLength: 350, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    Outcome = table.Column<int>(type: "int", nullable: false),
                    AttachmentEvidenceJson = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    WarningSummary = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ErrorSummary = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyMigrationRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegacyMigrationRecords_LegacyMigrationBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "LegacyMigrationBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "LegacyMigrationFailures",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    BatchId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    RecordId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    SourceSystem = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceType = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LegacyId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Stage = table.Column<int>(type: "int", nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SanitizedDetail = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Retryable = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyMigrationFailures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegacyMigrationFailures_LegacyMigrationBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "LegacyMigrationBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LegacyMigrationFailures_LegacyMigrationRecords_RecordId",
                        column: x => x.RecordId,
                        principalTable: "LegacyMigrationRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_LegacySource_LegacyId",
                table: "Receivables",
                columns: new[] { "LegacySource", "LegacyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Receipts_LegacySource_LegacyId",
                table: "Receipts",
                columns: new[] { "LegacySource", "LegacyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseClaims_LegacySource_LegacyId",
                table: "ExpenseClaims",
                columns: new[] { "LegacySource", "LegacyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LegacyAttachmentRegistrations_AttachmentId",
                table: "LegacyAttachmentRegistrations",
                column: "AttachmentId");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyAttachmentRegistrations_FileSha256",
                table: "LegacyAttachmentRegistrations",
                column: "FileSha256");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyAttachmentRegistrations_SourceSystem_SourceType_Legacy~",
                table: "LegacyAttachmentRegistrations",
                columns: new[] { "SourceSystem", "SourceType", "LegacyId", "SourceField" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationBatches_OperatorId",
                table: "LegacyMigrationBatches",
                column: "OperatorId");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationBatches_SourceKind_CreationTime",
                table: "LegacyMigrationBatches",
                columns: new[] { "SourceKind", "CreationTime" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationBatches_Status_UpdateTime",
                table: "LegacyMigrationBatches",
                columns: new[] { "Status", "UpdateTime" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationFailures_BatchId_ErrorCode",
                table: "LegacyMigrationFailures",
                columns: new[] { "BatchId", "ErrorCode" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationFailures_RecordId",
                table: "LegacyMigrationFailures",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationFailures_SourceSystem_SourceType_LegacyId",
                table: "LegacyMigrationFailures",
                columns: new[] { "SourceSystem", "SourceType", "LegacyId" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationRecords_BatchId_Outcome",
                table: "LegacyMigrationRecords",
                columns: new[] { "BatchId", "Outcome" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationRecords_SourceSystem_SourceType_LegacyId",
                table: "LegacyMigrationRecords",
                columns: new[] { "SourceSystem", "SourceType", "LegacyId" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationRecords_SuccessfulIdentity",
                table: "LegacyMigrationRecords",
                column: "SuccessfulIdentity",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LegacyAttachmentRegistrations");

            migrationBuilder.DropTable(
                name: "LegacyMigrationFailures");

            migrationBuilder.DropTable(
                name: "LegacyMigrationRecords");

            migrationBuilder.DropTable(
                name: "LegacyMigrationBatches");

            migrationBuilder.DropIndex(
                name: "IX_Receivables_LegacySource_LegacyId",
                table: "Receivables");

            migrationBuilder.DropIndex(
                name: "IX_Receipts_LegacySource_LegacyId",
                table: "Receipts");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseClaims_LegacySource_LegacyId",
                table: "ExpenseClaims");

            migrationBuilder.DropColumn(
                name: "LegacyId",
                table: "Receivables");

            migrationBuilder.DropColumn(
                name: "LegacyMigrationMetadataJson",
                table: "Receivables");

            migrationBuilder.DropColumn(
                name: "LegacySource",
                table: "Receivables");

            migrationBuilder.DropColumn(
                name: "LegacyId",
                table: "Receipts");

            migrationBuilder.DropColumn(
                name: "LegacyMigrationMetadataJson",
                table: "Receipts");

            migrationBuilder.DropColumn(
                name: "LegacySource",
                table: "Receipts");

            migrationBuilder.DropColumn(
                name: "LegacyId",
                table: "ExpenseClaims");

            migrationBuilder.DropColumn(
                name: "LegacyMigrationMetadataJson",
                table: "ExpenseClaims");

            migrationBuilder.DropColumn(
                name: "LegacySource",
                table: "ExpenseClaims");
        }
    }
}
