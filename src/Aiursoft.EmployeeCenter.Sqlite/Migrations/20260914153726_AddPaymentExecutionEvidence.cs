using System;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations;

[DbContext(typeof(SqliteContext))]
[Migration("20260914153726_AddPaymentExecutionEvidence")]
public partial class AddPaymentExecutionEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "BankTransferReference", table: "Payments", type: "TEXT", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<int>(name: "EvidenceStatus", table: "Payments", type: "INTEGER", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<string>(name: "ExecutionException", table: "Payments", type: "TEXT", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "ExecutionExceptionResolvedAt", table: "Payments", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(name: "ExecutionExceptionResolvedById", table: "Payments", type: "TEXT", maxLength: 255, nullable: true);
        migrationBuilder.AddColumn<string>(name: "PaymentVoucherPath", table: "Payments", type: "TEXT", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<string>(name: "RecipientAccountLast4", table: "Payments", type: "TEXT", maxLength: 12, nullable: true);
        migrationBuilder.AddColumn<string>(name: "RecipientAccountNameSnapshot", table: "Payments", type: "TEXT", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>(name: "RecipientBankAccountSnapshot", table: "Payments", type: "TEXT", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>(name: "RecipientBankNameSnapshot", table: "Payments", type: "TEXT", maxLength: 200, nullable: true);
        migrationBuilder.CreateIndex(name: "IX_Payments_ExecutionExceptionResolvedById", table: "Payments", column: "ExecutionExceptionResolvedById");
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
