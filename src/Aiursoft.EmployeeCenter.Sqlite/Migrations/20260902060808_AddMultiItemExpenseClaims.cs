using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddMultiItemExpenseClaims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "OwnerId",
                table: "AttachmentLinks",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(long),
                oldType: "INTEGER");

            migrationBuilder.CreateTable(
                name: "ExpenseClaims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ClaimNo = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    SubmitterId = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    SubmitterDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CompanyEntityId = table.Column<int>(type: "INTEGER", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Purpose = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ClaimCurrency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    SubmittedTotal = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    ApprovedTotal = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    BusinessStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    ApprovalStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    InvoiceComplianceStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    PaymentStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    SubmittedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    PaidAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    PaidById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    FinanceComment = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseClaims_AspNetUsers_PaidById",
                        column: x => x.PaidById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExpenseClaims_AspNetUsers_SubmitterId",
                        column: x => x.SubmitterId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseClaims_CompanyEntities_CompanyEntityId",
                        column: x => x.CompanyEntityId,
                        principalTable: "CompanyEntities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseApprovalTasks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseClaimId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    StepType = table.Column<int>(type: "INTEGER", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    ProjectId = table.Column<int>(type: "INTEGER", nullable: true),
                    AssigneeUserId = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    AssigneeDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RequiredPermission = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ActedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ActedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Comment = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseApprovalTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseApprovalTasks_AspNetUsers_ActedById",
                        column: x => x.ActedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExpenseApprovalTasks_AspNetUsers_AssigneeUserId",
                        column: x => x.AssigneeUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExpenseApprovalTasks_ExpenseClaims_ExpenseClaimId",
                        column: x => x.ExpenseClaimId,
                        principalTable: "ExpenseClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExpenseApprovalTasks_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseClaimStatusHistories",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseClaimId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FromStatus = table.Column<int>(type: "INTEGER", nullable: true),
                    ToStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    ActorId = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    ActorDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseClaimStatusHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseClaimStatusHistories_ExpenseClaims_ExpenseClaimId",
                        column: x => x.ExpenseClaimId,
                        principalTable: "ExpenseClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseItems",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseClaimId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpenseDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CategoryCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Merchant = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    OriginalAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    OriginalCurrency = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    ExchangeRate = table.Column<decimal>(type: "TEXT", precision: 19, scale: 8, nullable: false),
                    ReimbursableAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    ApprovedAmount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: true),
                    PaymentMethod = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    PaidById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    PaidByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseItems_AspNetUsers_PaidById",
                        column: x => x.PaidById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExpenseItems_ExpenseClaims_ExpenseClaimId",
                        column: x => x.ExpenseClaimId,
                        principalTable: "ExpenseClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseCostAllocations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    CostObjectId = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 19, scale: 4, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseCostAllocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseCostAllocations_CostObjects_CostObjectId",
                        column: x => x.CostObjectId,
                        principalTable: "CostObjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseCostAllocations_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseApprovalTasks_ActedById",
                table: "ExpenseApprovalTasks",
                column: "ActedById");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseApprovalTasks_AssigneeUserId_Status_CreationTime",
                table: "ExpenseApprovalTasks",
                columns: new[] { "AssigneeUserId", "Status", "CreationTime" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseApprovalTasks_ExpenseClaimId_Attempt_StepType_ProjectId",
                table: "ExpenseApprovalTasks",
                columns: new[] { "ExpenseClaimId", "Attempt", "StepType", "ProjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseApprovalTasks_ProjectId",
                table: "ExpenseApprovalTasks",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseApprovalTasks_RequiredPermission_Status_CreationTime",
                table: "ExpenseApprovalTasks",
                columns: new[] { "RequiredPermission", "Status", "CreationTime" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseClaims_BusinessStatus_UpdateTime",
                table: "ExpenseClaims",
                columns: new[] { "BusinessStatus", "UpdateTime" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseClaims_ClaimNo",
                table: "ExpenseClaims",
                column: "ClaimNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseClaims_CompanyEntityId",
                table: "ExpenseClaims",
                column: "CompanyEntityId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseClaims_PaidById",
                table: "ExpenseClaims",
                column: "PaidById");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseClaims_SubmitterId_CreationTime",
                table: "ExpenseClaims",
                columns: new[] { "SubmitterId", "CreationTime" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseClaimStatusHistories_ExpenseClaimId_OccurredAt",
                table: "ExpenseClaimStatusHistories",
                columns: new[] { "ExpenseClaimId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseCostAllocations_CostObjectId",
                table: "ExpenseCostAllocations",
                column: "CostObjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseCostAllocations_ExpenseItemId_CostObjectId",
                table: "ExpenseCostAllocations",
                columns: new[] { "ExpenseItemId", "CostObjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItems_ExpenseClaimId_Sequence",
                table: "ExpenseItems",
                columns: new[] { "ExpenseClaimId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItems_PaidById",
                table: "ExpenseItems",
                column: "PaidById");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExpenseApprovalTasks");

            migrationBuilder.DropTable(
                name: "ExpenseClaimStatusHistories");

            migrationBuilder.DropTable(
                name: "ExpenseCostAllocations");

            migrationBuilder.DropTable(
                name: "ExpenseItems");

            migrationBuilder.DropTable(
                name: "ExpenseClaims");

            migrationBuilder.Sql("DELETE FROM AttachmentLinks WHERE OwnerType = 3;");
            migrationBuilder.AlterColumn<long>(
                name: "OwnerId",
                table: "AttachmentLinks",
                type: "INTEGER",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 100);
        }
    }
}
