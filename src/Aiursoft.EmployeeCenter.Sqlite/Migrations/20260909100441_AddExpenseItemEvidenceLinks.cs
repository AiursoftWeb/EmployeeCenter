using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddExpenseItemEvidenceLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExpenseItemEvidenceLinks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    AttachmentLinkId = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RemovedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseItemEvidenceLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseItemEvidenceLinks_AspNetUsers_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExpenseItemEvidenceLinks_AttachmentLinks_AttachmentLinkId",
                        column: x => x.AttachmentLinkId,
                        principalTable: "AttachmentLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseItemEvidenceLinks_ExpenseItems_ExpenseItemId",
                        column: x => x.ExpenseItemId,
                        principalTable: "ExpenseItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItemEvidenceLinks_AttachmentLinkId",
                table: "ExpenseItemEvidenceLinks",
                column: "AttachmentLinkId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItemEvidenceLinks_CreatedById",
                table: "ExpenseItemEvidenceLinks",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseItemEvidenceLinks_ExpenseItemId_AttachmentLinkId",
                table: "ExpenseItemEvidenceLinks",
                columns: new[] { "ExpenseItemId", "AttachmentLinkId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExpenseItemEvidenceLinks");
        }
    }
}
