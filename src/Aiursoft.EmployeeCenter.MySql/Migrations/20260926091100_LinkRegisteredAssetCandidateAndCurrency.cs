using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class LinkRegisteredAssetCandidateAndCurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssetCandidateId",
                table: "Assets",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "Assets",
                type: "varchar(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "CNY")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.Sql("UPDATE `Assets` SET `Currency` = 'USD';");

            migrationBuilder.CreateIndex(
                name: "IX_Assets_AssetCandidateId",
                table: "Assets",
                column: "AssetCandidateId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Assets_AssetCandidates_AssetCandidateId",
                table: "Assets",
                column: "AssetCandidateId",
                principalTable: "AssetCandidates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Assets_AssetCandidates_AssetCandidateId",
                table: "Assets");

            migrationBuilder.DropIndex(
                name: "IX_Assets_AssetCandidateId",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "AssetCandidateId",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "Assets");
        }
    }
}
