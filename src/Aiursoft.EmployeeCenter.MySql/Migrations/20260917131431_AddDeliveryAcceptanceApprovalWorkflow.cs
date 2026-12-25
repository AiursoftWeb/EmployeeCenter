using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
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
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAt",
                table: "DeliveryAcceptances",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DueDate",
                table: "DeliveryAcceptances",
                type: "datetime(6)",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<long>(
                name: "ReceivingVersion",
                table: "DeliveryAcceptances",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAt",
                table: "DeliveryAcceptances",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByDisplayName",
                table: "DeliveryAcceptances",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedById",
                table: "DeliveryAcceptances",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "DeliveryAcceptanceApprovalTasks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    DeliveryAcceptanceId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    StepType = table.Column<int>(type: "int", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: true),
                    AssigneeUserId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AssigneeDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequiredPermission = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ActedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Comment = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ActedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                        name: "FK_DeliveryAcceptanceApprovalTasks_DeliveryAcceptances_Delivery~",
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptances_SubmittedById",
                table: "DeliveryAcceptances",
                column: "SubmittedById");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_ActedById",
                table: "DeliveryAcceptanceApprovalTasks",
                column: "ActedById");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_AssigneeUserId_Status_Creati~",
                table: "DeliveryAcceptanceApprovalTasks",
                columns: new[] { "AssigneeUserId", "Status", "CreationTime" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_DeliveryAcceptanceId_Attempt~",
                table: "DeliveryAcceptanceApprovalTasks",
                columns: new[] { "DeliveryAcceptanceId", "Attempt", "StepType", "ProjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_ProjectId",
                table: "DeliveryAcceptanceApprovalTasks",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAcceptanceApprovalTasks_RequiredPermission_Status_Cr~",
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
