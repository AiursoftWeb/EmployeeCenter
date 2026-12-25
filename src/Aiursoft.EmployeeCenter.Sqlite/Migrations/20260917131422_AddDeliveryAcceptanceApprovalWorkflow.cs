using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryAcceptanceApprovalWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ApprovalAttempt",
                table: "DeliveryAcceptances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAt",
                table: "DeliveryAcceptances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DueDate",
                table: "DeliveryAcceptances",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<long>(
                name: "ReceivingVersion",
                table: "DeliveryAcceptances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAt",
                table: "DeliveryAcceptances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByDisplayName",
                table: "DeliveryAcceptances",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubmittedById",
                table: "DeliveryAcceptances",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DeliveryAcceptanceApprovalTasks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeliveryAcceptanceId = table.Column<Guid>(type: "TEXT", nullable: false),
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
                    table.PrimaryKey("PK_DeliveryAcceptanceApprovalTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DeliveryAcceptanceApprovalTasks_AspNetUsers_ActedById",
                        column: x => x.ActedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DeliveryAcceptanceApprovalTasks_AspNetUsers_AssigneeUserId",
                        column: x => x.AssigneeUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DeliveryAcceptanceApprovalTasks_DeliveryAcceptances_DeliveryAcceptanceId",
                        column: x => x.DeliveryAcceptanceId,
                        principalTable: "DeliveryAcceptances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DeliveryAcceptanceApprovalTasks_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptances_SubmittedById",
                table: "DeliveryAcceptances",
                column: "SubmittedById");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_ActedById",
                table: "DeliveryAcceptanceApprovalTasks",
                column: "ActedById");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_AssigneeUserId_Status_CreationTime",
                table: "DeliveryAcceptanceApprovalTasks",
                columns: new[] { "AssigneeUserId", "Status", "CreationTime" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_DeliveryAcceptanceId_Attempt_StepType_ProjectId",
                table: "DeliveryAcceptanceApprovalTasks",
                columns: new[] { "DeliveryAcceptanceId", "Attempt", "StepType", "ProjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_ProjectId",
                table: "DeliveryAcceptanceApprovalTasks",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_RequiredPermission_Status_CreationTime",
                table: "DeliveryAcceptanceApprovalTasks",
                columns: new[] { "RequiredPermission", "Status", "CreationTime" });

            // Existing delivery acceptances were fully posted under the prior direct-acceptance model.
            migrationBuilder.Sql("UPDATE DeliveryAcceptances SET Status = 6, SubmittedById = AcceptedById, SubmittedByDisplayName = AcceptedByDisplayName, SubmittedAt = CreationTime, ApprovedAt = CreationTime, DueDate = AcceptedAt WHERE Status = 0");

            migrationBuilder.AddForeignKey(
                name: "FK_DeliveryAcceptances_AspNetUsers_SubmittedById",
                table: "DeliveryAcceptances",
                column: "SubmittedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DeliveryAcceptances_AspNetUsers_SubmittedById",
                table: "DeliveryAcceptances");

            migrationBuilder.DropTable(
                name: "DeliveryAcceptanceApprovalTasks");

            migrationBuilder.DropIndex(
                name: "IX_DeliveryAcceptances_SubmittedById",
                table: "DeliveryAcceptances");

            migrationBuilder.DropColumn(
                name: "ApprovalAttempt",
                table: "DeliveryAcceptances");

            migrationBuilder.DropColumn(
                name: "ApprovedAt",
                table: "DeliveryAcceptances");

            migrationBuilder.DropColumn(
                name: "DueDate",
                table: "DeliveryAcceptances");

            migrationBuilder.DropColumn(
                name: "ReceivingVersion",
                table: "DeliveryAcceptances");

            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                table: "DeliveryAcceptances");

            migrationBuilder.DropColumn(
                name: "SubmittedByDisplayName",
                table: "DeliveryAcceptances");

            migrationBuilder.DropColumn(
                name: "SubmittedById",
                table: "DeliveryAcceptances");
        }
    }
}
