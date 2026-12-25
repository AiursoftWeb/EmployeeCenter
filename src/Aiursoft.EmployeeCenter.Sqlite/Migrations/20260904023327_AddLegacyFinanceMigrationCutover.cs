using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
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
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacyMigrationMetadataJson",
                table: "Receivables",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacySource",
                table: "Receivables",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacyId",
                table: "Receipts",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacyMigrationMetadataJson",
                table: "Receipts",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacySource",
                table: "Receipts",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacyId",
                table: "ExpenseClaims",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacyMigrationMetadataJson",
                table: "ExpenseClaims",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacySource",
                table: "ExpenseClaims",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LegacyAttachmentRegistrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceSystem = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    LegacyId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceField = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourcePathHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    FileSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    FileSize = table.Column<long>(type: "INTEGER", nullable: false),
                    AttachmentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false)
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
                });

            migrationBuilder.CreateTable(
                name: "LegacyMigrationBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Cursor = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ProcessedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SucceededCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SkippedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    FailedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    WarningCount = table.Column<int>(type: "INTEGER", nullable: false),
                    OperatorId = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    OperatorDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    MappingVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfigHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    EvidenceConfigHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SafeConfigSummaryJson = table.Column<string>(type: "TEXT", nullable: false),
                    ReconciliationJson = table.Column<string>(type: "TEXT", nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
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
                });

            migrationBuilder.CreateTable(
                name: "LegacyMigrationRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BatchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceSystem = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    LegacyId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    TargetType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    TargetId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    SourceFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    MappingVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfigHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SuccessfulIdentity = table.Column<string>(type: "TEXT", maxLength: 350, nullable: true),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Outcome = table.Column<int>(type: "INTEGER", nullable: false),
                    AttachmentEvidenceJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    WarningSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    ErrorSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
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
                });

            migrationBuilder.CreateTable(
                name: "LegacyMigrationFailures",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BatchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SourceSystem = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    LegacyId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Stage = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SanitizedDetail = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Retryable = table.Column<bool>(type: "INTEGER", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "TEXT", nullable: false)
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
                });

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
                name: "IX_LegacyAttachmentRegistrations_SourceSystem_SourceType_LegacyId_SourceField",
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
