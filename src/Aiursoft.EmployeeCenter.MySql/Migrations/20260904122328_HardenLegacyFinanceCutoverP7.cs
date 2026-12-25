using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class HardenLegacyFinanceCutoverP7 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayeeId",
                table: "CollectionChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayerId",
                table: "CollectionChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_CollectionChannels_Contracts_ContractId",
                table: "CollectionChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_CollectionRecords_CollectionChannels_ChannelId",
                table: "CollectionRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_Reimbursements_AspNetUsers_ReviewedById",
                table: "Reimbursements");

            migrationBuilder.DropForeignKey(
                name: "FK_Reimbursements_AspNetUsers_SubmitterId",
                table: "Reimbursements");

            migrationBuilder.AddColumn<string>(
                name: "ResolutionReason",
                table: "LegacyMigrationRecords",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "ResolvedAt",
                table: "LegacyMigrationRecords",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolvedById",
                table: "LegacyMigrationRecords",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "SupersededByRecordId",
                table: "LegacyMigrationRecords",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "ResolutionReason",
                table: "LegacyMigrationFailures",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "ResolvedAt",
                table: "LegacyMigrationFailures",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolvedById",
                table: "LegacyMigrationFailures",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "SupersededByRecordId",
                table: "LegacyMigrationFailures",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "ExecutionLease",
                table: "LegacyMigrationBatches",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "LeaseRevokedAt",
                table: "LegacyMigrationBatches",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LeaseRevokedByDisplayName",
                table: "LegacyMigrationBatches",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LeaseRevokedById",
                table: "LegacyMigrationBatches",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "TerminalReason",
                table: "LegacyMigrationBatches",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "LegacyCutoverMarkers",
                columns: table => new
                {
                    SourceKind = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    FinalizedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    FinalizedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FinalizedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FinalizationVersion = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyCutoverMarkers", x => x.SourceKind);
                    table.ForeignKey(
                        name: "FK_LegacyCutoverMarkers_AspNetUsers_FinalizedById",
                        column: x => x.FinalizedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationRecords_ResolvedById",
                table: "LegacyMigrationRecords",
                column: "ResolvedById");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationRecords_SupersededByRecordId",
                table: "LegacyMigrationRecords",
                column: "SupersededByRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationFailures_ResolvedById",
                table: "LegacyMigrationFailures",
                column: "ResolvedById");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationFailures_SupersededByRecordId",
                table: "LegacyMigrationFailures",
                column: "SupersededByRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationBatches_ExecutionLease",
                table: "LegacyMigrationBatches",
                column: "ExecutionLease",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LegacyMigrationBatches_LeaseRevokedById",
                table: "LegacyMigrationBatches",
                column: "LeaseRevokedById");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyCutoverMarkers_FinalizedById",
                table: "LegacyCutoverMarkers",
                column: "FinalizedById");

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayeeId",
                table: "CollectionChannels",
                column: "PayeeId",
                principalTable: "CompanyEntities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayerId",
                table: "CollectionChannels",
                column: "PayerId",
                principalTable: "CompanyEntities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionChannels_Contracts_ContractId",
                table: "CollectionChannels",
                column: "ContractId",
                principalTable: "Contracts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionRecords_CollectionChannels_ChannelId",
                table: "CollectionRecords",
                column: "ChannelId",
                principalTable: "CollectionChannels",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegacyMigrationBatches_AspNetUsers_LeaseRevokedById",
                table: "LegacyMigrationBatches",
                column: "LeaseRevokedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegacyMigrationFailures_AspNetUsers_ResolvedById",
                table: "LegacyMigrationFailures",
                column: "ResolvedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegacyMigrationFailures_LegacyMigrationRecords_SupersededByR~",
                table: "LegacyMigrationFailures",
                column: "SupersededByRecordId",
                principalTable: "LegacyMigrationRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegacyMigrationRecords_AspNetUsers_ResolvedById",
                table: "LegacyMigrationRecords",
                column: "ResolvedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegacyMigrationRecords_LegacyMigrationRecords_SupersededByRe~",
                table: "LegacyMigrationRecords",
                column: "SupersededByRecordId",
                principalTable: "LegacyMigrationRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Reimbursements_AspNetUsers_ReviewedById",
                table: "Reimbursements",
                column: "ReviewedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Reimbursements_AspNetUsers_SubmitterId",
                table: "Reimbursements",
                column: "SubmitterId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayeeId",
                table: "CollectionChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayerId",
                table: "CollectionChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_CollectionChannels_Contracts_ContractId",
                table: "CollectionChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_CollectionRecords_CollectionChannels_ChannelId",
                table: "CollectionRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_LegacyMigrationBatches_AspNetUsers_LeaseRevokedById",
                table: "LegacyMigrationBatches");

            migrationBuilder.DropForeignKey(
                name: "FK_LegacyMigrationFailures_AspNetUsers_ResolvedById",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropForeignKey(
                name: "FK_LegacyMigrationFailures_LegacyMigrationRecords_SupersededByR~",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropForeignKey(
                name: "FK_LegacyMigrationRecords_AspNetUsers_ResolvedById",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_LegacyMigrationRecords_LegacyMigrationRecords_SupersededByRe~",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_Reimbursements_AspNetUsers_ReviewedById",
                table: "Reimbursements");

            migrationBuilder.DropForeignKey(
                name: "FK_Reimbursements_AspNetUsers_SubmitterId",
                table: "Reimbursements");

            migrationBuilder.DropTable(
                name: "LegacyCutoverMarkers");

            migrationBuilder.DropIndex(
                name: "IX_LegacyMigrationRecords_ResolvedById",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropIndex(
                name: "IX_LegacyMigrationRecords_SupersededByRecordId",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropIndex(
                name: "IX_LegacyMigrationFailures_ResolvedById",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropIndex(
                name: "IX_LegacyMigrationFailures_SupersededByRecordId",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropIndex(
                name: "IX_LegacyMigrationBatches_ExecutionLease",
                table: "LegacyMigrationBatches");

            migrationBuilder.DropIndex(
                name: "IX_LegacyMigrationBatches_LeaseRevokedById",
                table: "LegacyMigrationBatches");

            migrationBuilder.DropColumn(
                name: "ResolutionReason",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropColumn(
                name: "ResolvedAt",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropColumn(
                name: "ResolvedById",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropColumn(
                name: "SupersededByRecordId",
                table: "LegacyMigrationRecords");

            migrationBuilder.DropColumn(
                name: "ResolutionReason",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropColumn(
                name: "ResolvedAt",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropColumn(
                name: "ResolvedById",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropColumn(
                name: "SupersededByRecordId",
                table: "LegacyMigrationFailures");

            migrationBuilder.DropColumn(
                name: "ExecutionLease",
                table: "LegacyMigrationBatches");

            migrationBuilder.DropColumn(
                name: "LeaseRevokedAt",
                table: "LegacyMigrationBatches");

            migrationBuilder.DropColumn(
                name: "LeaseRevokedByDisplayName",
                table: "LegacyMigrationBatches");

            migrationBuilder.DropColumn(
                name: "LeaseRevokedById",
                table: "LegacyMigrationBatches");

            migrationBuilder.DropColumn(
                name: "TerminalReason",
                table: "LegacyMigrationBatches");

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayeeId",
                table: "CollectionChannels",
                column: "PayeeId",
                principalTable: "CompanyEntities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionChannels_CompanyEntities_PayerId",
                table: "CollectionChannels",
                column: "PayerId",
                principalTable: "CompanyEntities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionChannels_Contracts_ContractId",
                table: "CollectionChannels",
                column: "ContractId",
                principalTable: "Contracts",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionRecords_CollectionChannels_ChannelId",
                table: "CollectionRecords",
                column: "ChannelId",
                principalTable: "CollectionChannels",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Reimbursements_AspNetUsers_ReviewedById",
                table: "Reimbursements",
                column: "ReviewedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_Reimbursements_AspNetUsers_SubmitterId",
                table: "Reimbursements",
                column: "SubmitterId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
