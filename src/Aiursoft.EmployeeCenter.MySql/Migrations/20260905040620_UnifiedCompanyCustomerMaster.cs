using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class UnifiedCompanyCustomerMaster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "ShortName",
                table: "Customers",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(100)",
                oldMaxLength: 100,
                oldNullable: true)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "CompanyEntityId",
                table: "Customers",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanBeCustomer",
                table: "CompanyEntities",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanOwnProjects",
                table: "CompanyEntities",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CustomerCode",
                table: "CompanyEntities",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "CompanyEntities",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.Sql("""
                UPDATE Customers customer
                JOIN (
                    SELECT UPPER(TRIM(EntityCode)) normalized, MIN(Id) companyId
                    FROM CompanyEntities GROUP BY UPPER(TRIM(EntityCode)) HAVING COUNT(*) = 1
                ) companyMatch ON companyMatch.normalized = UPPER(TRIM(customer.TaxIdentifier))
                JOIN (
                    SELECT UPPER(TRIM(TaxIdentifier)) normalized FROM Customers
                    WHERE TaxIdentifier IS NOT NULL AND TRIM(TaxIdentifier) <> ''
                    GROUP BY UPPER(TRIM(TaxIdentifier)) HAVING COUNT(*) = 1
                ) customerMatch ON customerMatch.normalized = UPPER(TRIM(customer.TaxIdentifier))
                SET customer.CompanyEntityId = companyMatch.companyId
                WHERE customer.CompanyEntityId IS NULL;
                """);

            migrationBuilder.Sql("""
                UPDATE Customers customer
                JOIN (
                    SELECT UPPER(TRIM(company.CompanyName)) normalized, MIN(company.Id) companyId
                    FROM CompanyEntities company LEFT JOIN Customers linked ON linked.CompanyEntityId = company.Id
                    WHERE linked.Id IS NULL GROUP BY UPPER(TRIM(company.CompanyName)) HAVING COUNT(*) = 1
                ) companyMatch ON companyMatch.normalized = UPPER(TRIM(customer.LegalName))
                JOIN (
                    SELECT UPPER(TRIM(LegalName)) normalized FROM Customers
                    WHERE CompanyEntityId IS NULL AND (TaxIdentifier IS NULL OR TRIM(TaxIdentifier) = '')
                    GROUP BY UPPER(TRIM(LegalName)) HAVING COUNT(*) = 1
                ) customerMatch ON customerMatch.normalized = UPPER(TRIM(customer.LegalName))
                SET customer.CompanyEntityId = companyMatch.companyId
                WHERE customer.CompanyEntityId IS NULL AND (customer.TaxIdentifier IS NULL OR TRIM(customer.TaxIdentifier) = '');
                """);

            migrationBuilder.Sql("""
                UPDATE CompanyEntities company JOIN Customers customer ON customer.CompanyEntityId = company.Id
                SET company.CustomerCode = customer.Code, company.CanBeCustomer = 1, company.IsActive = customer.IsActive;
                """);

            migrationBuilder.Sql("""
                INSERT INTO CompanyEntities
                    (CompanyName, CompanyNameEnglish, EntityCode, RegisteredAddress, BaseCurrency,
                     CustomerCode, CanBeCustomer, CanOwnProjects, IsActive, CreateLedger, CreationTime, UpdateTime)
                SELECT customer.LegalName, customer.ShortName,
                       CASE
                           WHEN customer.TaxIdentifier IS NOT NULL AND TRIM(customer.TaxIdentifier) <> ''
                                AND (SELECT COUNT(*) FROM Customers other
                                     WHERE other.CompanyEntityId IS NULL AND other.TaxIdentifier IS NOT NULL
                                       AND UPPER(TRIM(other.TaxIdentifier)) = UPPER(TRIM(customer.TaxIdentifier))) = 1
                                AND NOT EXISTS (SELECT 1 FROM CompanyEntities company
                                                WHERE UPPER(TRIM(company.EntityCode)) = UPPER(TRIM(customer.TaxIdentifier)))
                               THEN TRIM(customer.TaxIdentifier)
                           WHEN NOT EXISTS (SELECT 1 FROM CompanyEntities company
                                            WHERE UPPER(TRIM(company.EntityCode)) = CONCAT('CUSTOMER-', customer.Id))
                               THEN CONCAT('CUSTOMER-', customer.Id)
                           ELSE CONCAT('CUSTOMER-', customer.Id, '-ADAPTER')
                       END,
                       customer.RegisteredAddress, customer.BaseCurrency, customer.Code, 1, 0,
                       customer.IsActive, 0, customer.CreationTime, customer.UpdateTime
                FROM Customers customer WHERE customer.CompanyEntityId IS NULL;
                """);

            migrationBuilder.Sql("""
                UPDATE Customers customer JOIN CompanyEntities company ON company.CustomerCode = customer.Code
                SET customer.CompanyEntityId = company.Id WHERE customer.CompanyEntityId IS NULL;
                """);

            migrationBuilder.Sql("""
                UPDATE CompanyEntities company
                SET company.CustomerCode = CASE
                        WHEN CHAR_LENGTH(TRIM(company.EntityCode)) BETWEEN 1 AND 50
                             AND TRIM(company.EntityCode) REGEXP '^[A-Za-z0-9_-]+$'
                             AND (SELECT COUNT(*) FROM CompanyEntities other
                                  WHERE UPPER(TRIM(other.EntityCode)) = UPPER(TRIM(company.EntityCode))) = 1
                             AND NOT EXISTS (SELECT 1 FROM Customers customer
                                             WHERE UPPER(customer.Code) = UPPER(TRIM(company.EntityCode)))
                            THEN UPPER(TRIM(company.EntityCode))
                        WHEN NOT EXISTS (SELECT 1 FROM Customers customer
                                        WHERE UPPER(customer.Code) = CONCAT('ENTITY-', company.Id))
                            THEN CONCAT('ENTITY-', company.Id)
                        ELSE CONCAT('ENTITY-', company.Id, '-COMPANY')
                    END,
                    company.CanBeCustomer = 1
                WHERE NOT EXISTS (SELECT 1 FROM Customers customer WHERE customer.CompanyEntityId = company.Id);
                """);

            migrationBuilder.Sql("""
                INSERT INTO Customers
                    (CompanyEntityId, Code, LegalName, ShortName, TaxIdentifier, RegisteredAddress,
                     BaseCurrency, IsInternal, IsActive, Version, CreationTime, UpdateTime)
                SELECT company.Id, company.CustomerCode, company.CompanyName, company.CompanyNameEnglish,
                       company.EntityCode, company.RegisteredAddress, company.BaseCurrency,
                       CASE WHEN company.CustomerCode = 'INTERNAL-AIURSOFT' THEN 1 ELSE 0 END,
                       company.IsActive, 0, company.CreationTime, company.UpdateTime
                FROM CompanyEntities company
                WHERE NOT EXISTS (SELECT 1 FROM Customers customer WHERE customer.CompanyEntityId = company.Id);
                """);

            migrationBuilder.Sql("""
                UPDATE CompanyEntities company SET company.CanOwnProjects = 1
                WHERE company.CreateLedger = 1
                   OR EXISTS (SELECT 1 FROM Projects referenced WHERE referenced.OwningCompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM SalesContracts referenced WHERE referenced.SellerCompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM SalesInvoices referenced WHERE referenced.SellerCompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM PurchaseContracts referenced WHERE referenced.BuyerCompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM PurchaseOrders referenced WHERE referenced.BuyerCompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM Payables referenced WHERE referenced.BuyerCompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM ExpenseClaims referenced WHERE referenced.CompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM Payments referenced WHERE referenced.CompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM Receipts referenced WHERE referenced.CompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM FinanceAccounts referenced WHERE referenced.CompanyEntityId = company.Id)
                   OR EXISTS (SELECT 1 FROM CollectionChannels referenced WHERE referenced.PayeeId = company.Id);
                """);

            migrationBuilder.Sql("""
                UPDATE Customers customer JOIN CompanyEntities company ON company.Id = customer.CompanyEntityId
                SET customer.Code = company.CustomerCode, customer.LegalName = company.CompanyName,
                    customer.ShortName = company.CompanyNameEnglish, customer.TaxIdentifier = company.EntityCode,
                    customer.RegisteredAddress = company.RegisteredAddress, customer.BaseCurrency = company.BaseCurrency,
                    customer.IsActive = CASE WHEN company.CanBeCustomer = 1 THEN company.IsActive ELSE 0 END;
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

            migrationBuilder.AlterColumn<string>(
                name: "ShortName",
                table: "Customers",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(200)",
                oldMaxLength: 200,
                oldNullable: true)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");
        }
    }
}
