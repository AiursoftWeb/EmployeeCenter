using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseContractOwnerConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ConfirmationAssigneeId",
                table: "PurchaseContracts",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ConfirmationReturnReason",
                table: "PurchaseContracts",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmationSubmittedAt",
                table: "PurchaseContracts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OwnerConfirmedAt",
                table: "PurchaseContracts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OwnerConfirmedById",
                table: "PurchaseContracts",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "RequiresOwnerConfirmation",
                table: "PurchaseContracts",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ConfirmationAssigneeId",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "ConfirmationReturnReason",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "ConfirmationSubmittedAt",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "OwnerConfirmedAt",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "OwnerConfirmedById",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "RequiresOwnerConfirmation",
                table: "PurchaseContracts");
        }
    }
}
