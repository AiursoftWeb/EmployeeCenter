using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class UnifiedCompanyCustomerMaster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CompanyEntityId",
                table: "Customers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanBeCustomer",
                table: "CompanyEntities",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanOwnProjects",
                table: "CompanyEntities",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CustomerCode",
                table: "CompanyEntities",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "CompanyEntities",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.Sql("""
                UPDATE Customers
                SET CompanyEntityId = (
                    SELECT MIN(company.Id)
                    FROM CompanyEntities AS company
                    WHERE UPPER(TRIM(company.EntityCode)) = UPPER(TRIM(Customers.TaxIdentifier)))
                WHERE CompanyEntityId IS NULL
                  AND TaxIdentifier IS NOT NULL AND TRIM(TaxIdentifier) <> ''
                  AND (SELECT COUNT(*) FROM CompanyEntities AS company
                       WHERE UPPER(TRIM(company.EntityCode)) = UPPER(TRIM(Customers.TaxIdentifier))) = 1
                  AND (SELECT COUNT(*) FROM Customers AS other
                       WHERE other.TaxIdentifier IS NOT NULL
                         AND UPPER(TRIM(other.TaxIdentifier)) = UPPER(TRIM(Customers.TaxIdentifier))) = 1;
                """);

            migrationBuilder.Sql("""
                UPDATE Customers
                SET CompanyEntityId = (
                    SELECT MIN(company.Id)
                    FROM CompanyEntities AS company
                    WHERE UPPER(TRIM(company.CompanyName)) = UPPER(TRIM(Customers.LegalName))
                      AND NOT EXISTS (SELECT 1 FROM Customers AS linked WHERE linked.CompanyEntityId = company.Id))
                WHERE CompanyEntityId IS NULL
                  AND (TaxIdentifier IS NULL OR TRIM(TaxIdentifier) = '')
                  AND (SELECT COUNT(*) FROM CompanyEntities AS company
                       WHERE UPPER(TRIM(company.CompanyName)) = UPPER(TRIM(Customers.LegalName))
                         AND NOT EXISTS (SELECT 1 FROM Customers AS linked WHERE linked.CompanyEntityId = company.Id)) = 1
                  AND (SELECT COUNT(*) FROM Customers AS other
                       WHERE other.CompanyEntityId IS NULL
                         AND (other.TaxIdentifier IS NULL OR TRIM(other.TaxIdentifier) = '')
                         AND UPPER(TRIM(other.LegalName)) = UPPER(TRIM(Customers.LegalName))) = 1;
                """);

            migrationBuilder.Sql("""
                UPDATE CompanyEntities
                SET CustomerCode = (SELECT customer.Code FROM Customers AS customer WHERE customer.CompanyEntityId = CompanyEntities.Id),
                    CanBeCustomer = 1,
                    IsActive = (SELECT customer.IsActive FROM Customers AS customer WHERE customer.CompanyEntityId = CompanyEntities.Id)
                WHERE EXISTS (SELECT 1 FROM Customers AS customer WHERE customer.CompanyEntityId = CompanyEntities.Id);
                """);

            migrationBuilder.Sql("""
                INSERT INTO CompanyEntities
                    (CompanyName, CompanyNameEnglish, EntityCode, RegisteredAddress, BaseCurrency,
                     CustomerCode, CanBeCustomer, CanOwnProjects, IsActive, CreateLedger, CreationTime, UpdateTime)
                SELECT customer.LegalName, customer.ShortName,
                       CASE
                           WHEN customer.TaxIdentifier IS NOT NULL AND TRIM(customer.TaxIdentifier) <> ''
                                AND (SELECT COUNT(*) FROM Customers AS other
                                     WHERE other.CompanyEntityId IS NULL AND other.TaxIdentifier IS NOT NULL
                                       AND UPPER(TRIM(other.TaxIdentifier)) = UPPER(TRIM(customer.TaxIdentifier))) = 1
                                AND NOT EXISTS (SELECT 1 FROM CompanyEntities AS company
                                                WHERE UPPER(TRIM(company.EntityCode)) = UPPER(TRIM(customer.TaxIdentifier)))
                               THEN TRIM(customer.TaxIdentifier)
                           WHEN NOT EXISTS (SELECT 1 FROM CompanyEntities AS company
                                            WHERE UPPER(TRIM(company.EntityCode)) = 'CUSTOMER-' || customer.Id)
                               THEN 'CUSTOMER-' || customer.Id
                           ELSE 'CUSTOMER-' || customer.Id || '-ADAPTER'
                       END,
                       customer.RegisteredAddress, customer.BaseCurrency, customer.Code, 1, 0,
                       customer.IsActive, 0, customer.CreationTime, customer.UpdateTime
                FROM Customers AS customer
                WHERE customer.CompanyEntityId IS NULL;
                """);

            migrationBuilder.Sql("""
                UPDATE Customers
                SET CompanyEntityId = (SELECT company.Id FROM CompanyEntities AS company WHERE company.CustomerCode = Customers.Code)
                WHERE CompanyEntityId IS NULL;
                """);

            migrationBuilder.Sql("""
                UPDATE CompanyEntities
                SET CustomerCode = CASE
                        WHEN LENGTH(TRIM(EntityCode)) BETWEEN 1 AND 50
                             AND TRIM(EntityCode) NOT GLOB '*[^A-Za-z0-9_-]*'
                             AND (SELECT COUNT(*) FROM CompanyEntities AS other
                                  WHERE UPPER(TRIM(other.EntityCode)) = UPPER(TRIM(CompanyEntities.EntityCode))) = 1
                             AND NOT EXISTS (SELECT 1 FROM Customers AS customer
                                             WHERE UPPER(customer.Code) = UPPER(TRIM(CompanyEntities.EntityCode)))
                            THEN UPPER(TRIM(EntityCode))
                        WHEN NOT EXISTS (SELECT 1 FROM Customers AS customer WHERE UPPER(customer.Code) = 'ENTITY-' || Id)
                            THEN 'ENTITY-' || Id
                        ELSE 'ENTITY-' || Id || '-COMPANY'
                    END,
                    CanBeCustomer = 1
                WHERE NOT EXISTS (SELECT 1 FROM Customers AS customer WHERE customer.CompanyEntityId = CompanyEntities.Id);
                """);

            migrationBuilder.Sql("""
                INSERT INTO Customers
                    (CompanyEntityId, Code, LegalName, ShortName, TaxIdentifier, RegisteredAddress,
                     BaseCurrency, IsInternal, IsActive, Version, CreationTime, UpdateTime)
                SELECT company.Id, company.CustomerCode, company.CompanyName, company.CompanyNameEnglish,
                       company.EntityCode, company.RegisteredAddress, company.BaseCurrency,
                       CASE WHEN company.CustomerCode = 'INTERNAL-AIURSOFT' THEN 1 ELSE 0 END,
                       company.IsActive, 0, company.CreationTime, company.UpdateTime
                FROM CompanyEntities AS company
                WHERE NOT EXISTS (SELECT 1 FROM Customers AS customer WHERE customer.CompanyEntityId = company.Id);
                """);

            migrationBuilder.Sql("""
                UPDATE CompanyEntities
                SET CanOwnProjects = 1
                WHERE CreateLedger = 1
                   OR EXISTS (SELECT 1 FROM Projects referenced WHERE referenced.OwningCompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM SalesContracts referenced WHERE referenced.SellerCompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM SalesInvoices referenced WHERE referenced.SellerCompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM PurchaseContracts referenced WHERE referenced.BuyerCompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM PurchaseOrders referenced WHERE referenced.BuyerCompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM Payables referenced WHERE referenced.BuyerCompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM ExpenseClaims referenced WHERE referenced.CompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM Payments referenced WHERE referenced.CompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM Receipts referenced WHERE referenced.CompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM FinanceAccounts referenced WHERE referenced.CompanyEntityId = CompanyEntities.Id)
                   OR EXISTS (SELECT 1 FROM CollectionChannels referenced WHERE referenced.PayeeId = CompanyEntities.Id);
                """);

            migrationBuilder.Sql("""
                UPDATE Customers
                SET Code = (SELECT company.CustomerCode FROM CompanyEntities AS company WHERE company.Id = Customers.CompanyEntityId),
                    LegalName = (SELECT company.CompanyName FROM CompanyEntities AS company WHERE company.Id = Customers.CompanyEntityId),
                    ShortName = (SELECT company.CompanyNameEnglish FROM CompanyEntities AS company WHERE company.Id = Customers.CompanyEntityId),
                    TaxIdentifier = (SELECT company.EntityCode FROM CompanyEntities AS company WHERE company.Id = Customers.CompanyEntityId),
                    RegisteredAddress = (SELECT company.RegisteredAddress FROM CompanyEntities AS company WHERE company.Id = Customers.CompanyEntityId),
                    BaseCurrency = (SELECT company.BaseCurrency FROM CompanyEntities AS company WHERE company.Id = Customers.CompanyEntityId),
                    IsActive = (SELECT CASE WHEN company.CanBeCustomer = 1 THEN company.IsActive ELSE 0 END
                                FROM CompanyEntities AS company WHERE company.Id = Customers.CompanyEntityId)
                WHERE CompanyEntityId IS NOT NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Customers_CompanyEntityId",
                table: "Customers",
                column: "CompanyEntityId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CompanyEntities_CustomerCode",
                table: "CompanyEntities",
                column: "CustomerCode",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Customers_CompanyEntities_CompanyEntityId",
                table: "Customers",
                column: "CompanyEntityId",
                principalTable: "CompanyEntities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Customers_CompanyEntities_CompanyEntityId",
                table: "Customers");

            migrationBuilder.DropIndex(
                name: "IX_Customers_CompanyEntityId",
                table: "Customers");

            migrationBuilder.DropIndex(
                name: "IX_CompanyEntities_CustomerCode",
                table: "CompanyEntities");

            migrationBuilder.DropColumn(
                name: "CompanyEntityId",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "CanBeCustomer",
                table: "CompanyEntities");

            migrationBuilder.DropColumn(
                name: "CanOwnProjects",
                table: "CompanyEntities");

            migrationBuilder.DropColumn(
                name: "CustomerCode",
                table: "CompanyEntities");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "CompanyEntities");
        }
    }
}
