using System;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations;

[DbContext(typeof(SqliteContext))]
[Migration("20260914155437_AddPaymentEvidenceSubmitter")]
public partial class AddPaymentEvidenceSubmitter : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "EvidenceSubmittedAt", table: "Payments", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(name: "EvidenceSubmittedById", table: "Payments", type: "TEXT", maxLength: 255, nullable: true);
        migrationBuilder.CreateIndex(name: "IX_Payments_EvidenceSubmittedById", table: "Payments", column: "EvidenceSubmittedById");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Payments_EvidenceSubmittedById", table: "Payments");
        migrationBuilder.DropColumn(name: "EvidenceSubmittedAt", table: "Payments");
        migrationBuilder.DropColumn(name: "EvidenceSubmittedById", table: "Payments");
    }
}
