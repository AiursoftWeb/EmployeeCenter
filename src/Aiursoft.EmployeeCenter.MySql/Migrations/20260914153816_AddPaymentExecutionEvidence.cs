using System;
using Aiursoft.EmployeeCenter.MySql;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations;

[DbContext(typeof(MySqlContext))]
[Migration("20260914153816_AddPaymentExecutionEvidence")]
public partial class AddPaymentExecutionEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "BankTransferReference", table: "Payments", type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.AddColumn<int>(name: "EvidenceStatus", table: "Payments", type: "int", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<string>(name: "ExecutionException", table: "Payments", type: "varchar(500)", maxLength: 500, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.AddColumn<DateTime>(name: "ExecutionExceptionResolvedAt", table: "Payments", type: "datetime(6)", nullable: true);
        migrationBuilder.AddColumn<string>(name: "ExecutionExceptionResolvedById", table: "Payments", type: "varchar(255)", maxLength: 255, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.AddColumn<string>(name: "PaymentVoucherPath", table: "Payments", type: "varchar(500)", maxLength: 500, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.AddColumn<string>(name: "RecipientAccountLast4", table: "Payments", type: "varchar(12)", maxLength: 12, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.AddColumn<string>(name: "RecipientAccountNameSnapshot", table: "Payments", type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.AddColumn<string>(name: "RecipientBankAccountSnapshot", table: "Payments", type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.AddColumn<string>(name: "RecipientBankNameSnapshot", table: "Payments", type: "varchar(200)", maxLength: 200, nullable: true).Annotation("MySql:CharSet", "utf8mb4");
        migrationBuilder.CreateIndex(name: "IX_Payments_ExecutionExceptionResolvedById", table: "Payments", column: "ExecutionExceptionResolvedById");
        migrationBuilder.AddForeignKey(name: "FK_Payments_AspNetUsers_ExecutionExceptionResolvedById", table: "Payments", column: "ExecutionExceptionResolvedById", principalTable: "AspNetUsers", principalColumn: "Id", onDelete: ReferentialAction.SetNull);
        migrationBuilder.Sql("""
            UPDATE Payments
            SET EvidenceStatus = 3,
                ExecutionException = 'Payment information is missing. The historical payment must be corrected using the original bank evidence; do not reconstruct or guess the recipient account.'
            WHERE Purpose = 1
              AND BusinessStatus = 4
              AND (RecipientBankNameSnapshot IS NULL OR RecipientBankNameSnapshot = ''
                   OR RecipientAccountNameSnapshot IS NULL OR RecipientAccountNameSnapshot = ''
                   OR RecipientBankAccountSnapshot IS NULL OR RecipientBankAccountSnapshot = ''
                   OR RecipientAccountLast4 IS NULL OR RecipientAccountLast4 = ''
                   OR BankTransferReference IS NULL OR BankTransferReference = ''
                   OR PaymentVoucherPath IS NULL OR PaymentVoucherPath = '');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_Payments_AspNetUsers_ExecutionExceptionResolvedById", table: "Payments");
        migrationBuilder.DropIndex(name: "IX_Payments_ExecutionExceptionResolvedById", table: "Payments");
        migrationBuilder.DropColumn(name: "BankTransferReference", table: "Payments");
        migrationBuilder.DropColumn(name: "EvidenceStatus", table: "Payments");
        migrationBuilder.DropColumn(name: "ExecutionException", table: "Payments");
        migrationBuilder.DropColumn(name: "ExecutionExceptionResolvedAt", table: "Payments");
        migrationBuilder.DropColumn(name: "ExecutionExceptionResolvedById", table: "Payments");
        migrationBuilder.DropColumn(name: "PaymentVoucherPath", table: "Payments");
        migrationBuilder.DropColumn(name: "RecipientAccountLast4", table: "Payments");
        migrationBuilder.DropColumn(name: "RecipientAccountNameSnapshot", table: "Payments");
        migrationBuilder.DropColumn(name: "RecipientBankAccountSnapshot", table: "Payments");
        migrationBuilder.DropColumn(name: "RecipientBankNameSnapshot", table: "Payments");
    }
}
