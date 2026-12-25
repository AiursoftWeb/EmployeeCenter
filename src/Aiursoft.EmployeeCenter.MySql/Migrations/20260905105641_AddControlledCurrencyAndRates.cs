using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    public partial class AddControlledCurrencyAndRates : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CurrencyDefinitions",
                columns: table => new
                {
                    Code = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false).Annotation("MySql:CharSet", "utf8mb4"),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false).Annotation("MySql:CharSet", "utf8mb4"),
                    Symbol = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false).Annotation("MySql:CharSet", "utf8mb4"),
                    DecimalPlaces = table.Column<int>(type: "int", nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    UpdatedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    UpdatedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table => table.PrimaryKey("PK_CurrencyDefinitions", x => x.Code))
                .Annotation("MySql:CharSet", "utf8mb4");

            SeedAndBackfillCurrencies(migrationBuilder);

            migrationBuilder.CreateTable(
                name: "ExchangeRateDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    FromCurrencyCode = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false).Annotation("MySql:CharSet", "utf8mb4"),
                    ToCurrencyCode = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false).Annotation("MySql:CharSet", "utf8mb4"),
                    Rate = table.Column<decimal>(type: "decimal(19,8)", precision: 19, scale: 8, nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Source = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    DeactivatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DeactivatedById = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true).Annotation("MySql:CharSet", "utf8mb4"),
                    DeactivatedByDisplayName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true).Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeRateDefinitions", x => x.Id);
                    table.ForeignKey("FK_ExchangeRateDefinitions_CurrencyDefinitions_FromCurrencyCode", x => x.FromCurrencyCode, "CurrencyDefinitions", "Code", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_ExchangeRateDefinitions_CurrencyDefinitions_ToCurrencyCode", x => x.ToCurrencyCode, "CurrencyDefinitions", "Code", onDelete: ReferentialAction.Restrict);
                }).Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex("IX_CurrencyDefinitions_IsActive_DisplayOrder_Code", "CurrencyDefinitions", new[] { "IsActive", "DisplayOrder", "Code" });
            migrationBuilder.CreateIndex("IX_ExchangeRateDefinitions_FromCurrencyCode_ToCurrencyCode_Effe~", "ExchangeRateDefinitions", new[] { "FromCurrencyCode", "ToCurrencyCode", "EffectiveFrom" }, unique: true);
            migrationBuilder.CreateIndex("IX_ExchangeRateDefinitions_FromCurrencyCode_ToCurrencyCode_IsAc~", "ExchangeRateDefinitions", new[] { "FromCurrencyCode", "ToCurrencyCode", "IsActive", "EffectiveFrom" });
            migrationBuilder.CreateIndex("IX_ExchangeRateDefinitions_ToCurrencyCode", "ExchangeRateDefinitions", "ToCurrencyCode");
        }

        private static void SeedAndBackfillCurrencies(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT IGNORE INTO CurrencyDefinitions
                    (Code, Name, Symbol, DecimalPlaces, DisplayOrder, IsActive, Version, CreationTime, UpdateTime, CreatedByDisplayName, UpdatedByDisplayName)
                VALUES
                    ('CNY','Chinese Yuan','¥',2,10,1,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),'Migration seed','Migration seed'),
                    ('USD','US Dollar','$',2,20,1,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),'Migration seed','Migration seed'),
                    ('HKD','Hong Kong Dollar','HK$',2,30,1,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),'Migration seed','Migration seed'),
                    ('EUR','Euro','€',2,40,1,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),'Migration seed','Migration seed'),
                    ('GBP','Pound Sterling','£',2,50,1,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),'Migration seed','Migration seed'),
                    ('JPY','Japanese Yen','¥',0,60,1,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),'Migration seed','Migration seed')
                """);
            migrationBuilder.Sql("""
                INSERT IGNORE INTO CurrencyDefinitions
                    (Code, Name, Symbol, DecimalPlaces, DisplayOrder, IsActive, Version, CreationTime, UpdateTime, CreatedByDisplayName, UpdatedByDisplayName)
                SELECT Code, CONCAT(Code, ' (legacy)'), Code, 2, 1000, 1, 0, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6), 'Migration backfill', 'Migration backfill'
                FROM (
                    SELECT UPPER(TRIM(BaseCurrency)) Code FROM CompanyEntities UNION SELECT UPPER(TRIM(Currency)) FROM FinanceAccounts
                    UNION SELECT UPPER(TRIM(Currency)) FROM Reimbursements UNION SELECT UPPER(TRIM(Currency)) FROM Payrolls
                    UNION SELECT UPPER(TRIM(Currency)) FROM IntangibleAssets UNION SELECT UPPER(TRIM(Currency)) FROM CollectionChannels
                    UNION SELECT UPPER(TRIM(Currency)) FROM Projects UNION SELECT UPPER(TRIM(Currency)) FROM CostObjects
                    UNION SELECT UPPER(TRIM(BaseCurrency)) FROM Customers UNION SELECT UPPER(TRIM(ClaimCurrency)) FROM ExpenseClaims
                    UNION SELECT UPPER(TRIM(OriginalCurrency)) FROM ExpenseItems UNION SELECT UPPER(TRIM(Currency)) FROM ExpenseStandards
                    UNION SELECT UPPER(TRIM(Currency)) FROM SalesContracts UNION SELECT UPPER(TRIM(Currency)) FROM InvoiceApplications
                    UNION SELECT UPPER(TRIM(Currency)) FROM SalesInvoices UNION SELECT UPPER(TRIM(Currency)) FROM Receivables
                    UNION SELECT UPPER(TRIM(Currency)) FROM Receipts UNION SELECT UPPER(TRIM(Currency)) FROM ProjectBudgets
                    UNION SELECT UPPER(TRIM(Currency)) FROM ProjectCosts UNION SELECT UPPER(TRIM(BaseCurrency)) FROM ProjectCosts
                    UNION SELECT UPPER(TRIM(Currency)) FROM Payments UNION SELECT UPPER(TRIM(Currency)) FROM InvoiceDocuments
                    UNION SELECT UPPER(TRIM(Currency)) FROM PurchaseContracts UNION SELECT UPPER(TRIM(Currency)) FROM PurchaseOrders
                    UNION SELECT UPPER(TRIM(Currency)) FROM DeliveryAcceptances UNION SELECT UPPER(TRIM(Currency)) FROM Payables
                ) legacy WHERE Code IS NOT NULL AND REGEXP_LIKE(Code, '^[A-Z0-9_-]{1,10}$', 'c')
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable("ExchangeRateDefinitions");
            migrationBuilder.DropTable("CurrencyDefinitions");
        }
    }
}
