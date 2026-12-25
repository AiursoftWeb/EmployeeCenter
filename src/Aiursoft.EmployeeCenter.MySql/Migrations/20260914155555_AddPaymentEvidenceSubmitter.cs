using System;
using Aiursoft.EmployeeCenter.MySql;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations;

[DbContext(typeof(MySqlContext))]
[Migration("20260914155555_AddPaymentEvidenceSubmitter")]
public partial class AddPaymentEvidenceSubmitter : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "EvidenceSubmittedAt", table: "Payments", type: "datetime(6)", nullable: true);
        migrationBuilder.AddColumn<string>(name: "EvidenceSubmittedById", table: "Payments", type: "varchar(255)", maxLength: 255, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.CreateIndex(name: "IX_Payments_EvidenceSubmittedById", table: "Payments", column: "EvidenceSubmittedById");
        migrationBuilder.AddForeignKey(name: "FK_Payments_AspNetUsers_EvidenceSubmittedById", table: "Payments", column: "EvidenceSubmittedById", principalTable: "AspNetUsers", principalColumn: "Id", onDelete: ReferentialAction.SetNull);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_Payments_AspNetUsers_EvidenceSubmittedById", table: "Payments");
        migrationBuilder.DropIndex(name: "IX_Payments_EvidenceSubmittedById", table: "Payments");
        migrationBuilder.DropColumn(name: "EvidenceSubmittedAt", table: "Payments");
        migrationBuilder.DropColumn(name: "EvidenceSubmittedById", table: "Payments");
    }
}
