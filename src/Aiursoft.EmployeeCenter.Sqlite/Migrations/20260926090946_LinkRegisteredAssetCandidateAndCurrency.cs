using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class LinkRegisteredAssetCandidateAndCurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite stores Guid keys as uppercase text; normalize legacy rows before adding a text FK.
            migrationBuilder.Sql("UPDATE \"AssetCandidates\" SET \"Id\" = upper(\"Id\") WHERE \"Id\" <> upper(\"Id\");");

            migrationBuilder.AddColumn<Guid>(
                name: "AssetCandidateId",
                table: "Assets",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "Assets",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                defaultValue: "CNY");

            migrationBuilder.Sql("UPDATE \"Assets\" SET \"Currency\" = 'USD';");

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
