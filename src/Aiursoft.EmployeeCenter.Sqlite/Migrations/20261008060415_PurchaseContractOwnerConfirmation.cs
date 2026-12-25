using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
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
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ConfirmationReturnReason",
                table: "PurchaseContracts",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmationSubmittedAt",
                table: "PurchaseContracts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OwnerConfirmedAt",
                table: "PurchaseContracts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OwnerConfirmedById",
                table: "PurchaseContracts",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresOwnerConfirmation",
                table: "PurchaseContracts",
                type: "INTEGER",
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
