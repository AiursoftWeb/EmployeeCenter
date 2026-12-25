using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddControlledCurrencyMaster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CurrencyDefinitions",
                columns: table => new
                {
                    Code = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Symbol = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    DecimalPlaces = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    CreatedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    UpdatedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    UpdatedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CurrencyDefinitions", x => x.Code);
                });

            migrationBuilder.Sql("""
                INSERT OR IGNORE INTO CurrencyDefinitions
                    (Code, Name, Symbol, DecimalPlaces, DisplayOrder, IsActive, Version, CreationTime, UpdateTime, CreatedByDisplayName, UpdatedByDisplayName)
                VALUES
                    ('CNY','Chinese Yuan','¥',2,10,1,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,'Migration seed','Migration seed'),
                    ('USD','US Dollar','$',2,20,1,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,'Migration seed','Migration seed'),
                    ('HKD','Hong Kong Dollar','HK$',2,30,1,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,'Migration seed','Migration seed'),
                    ('EUR','Euro','€',2,40,1,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,'Migration seed','Migration seed'),
                    ('GBP','Pound Sterling','£',2,50,1,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,'Migration seed','Migration seed'),
                    ('JPY','Japanese Yen','¥',0,60,1,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,'Migration seed','Migration seed')
                """);
            migrationBuilder.Sql("""
                INSERT OR IGNORE INTO CurrencyDefinitions
                    (Code, Name, Symbol, DecimalPlaces, DisplayOrder, IsActive, Version, CreationTime, UpdateTime, CreatedByDisplayName, UpdatedByDisplayName)
                SELECT Code, Code || ' (legacy)', Code, 2, 1000, 1, 0, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, 'Migration backfill', 'Migration backfill'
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
                ) legacy WHERE Code IS NOT NULL AND LENGTH(Code) BETWEEN 1 AND 10 AND Code NOT GLOB '*[^A-Z0-9_-]*'
                """);

            migrationBuilder.CreateTable(
                name: "ExchangeRateDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FromCurrencyCode = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    ToCurrencyCode = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Rate = table.Column<decimal>(type: "TEXT", precision: 19, scale: 8, nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    CreatedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    DeactivatedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DeactivatedById = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    DeactivatedByDisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeRateDefinitions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExchangeRateDefinitions_CurrencyDefinitions_FromCurrencyCode",
                        column: x => x.FromCurrencyCode,
                        principalTable: "CurrencyDefinitions",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExchangeRateDefinitions_CurrencyDefinitions_ToCurrencyCode",
                        column: x => x.ToCurrencyCode,
                        principalTable: "CurrencyDefinitions",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CurrencyDefinitions_IsActive_DisplayOrder_Code",
                table: "CurrencyDefinitions",
                columns: new[] { "IsActive", "DisplayOrder", "Code" });

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeRateDefinitions_FromCurrencyCode_ToCurrencyCode_EffectiveFrom",
                table: "ExchangeRateDefinitions",
                columns: new[] { "FromCurrencyCode", "ToCurrencyCode", "EffectiveFrom" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeRateDefinitions_FromCurrencyCode_ToCurrencyCode_IsActive_EffectiveFrom",
                table: "ExchangeRateDefinitions",
                columns: new[] { "FromCurrencyCode", "ToCurrencyCode", "IsActive", "EffectiveFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeRateDefinitions_ToCurrencyCode",
                table: "ExchangeRateDefinitions",
                column: "ToCurrencyCode");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExchangeRateDefinitions");

            migrationBuilder.DropTable(
                name: "CurrencyDefinitions");
        }
    }
}
