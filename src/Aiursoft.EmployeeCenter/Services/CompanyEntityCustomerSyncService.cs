using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services;

public class CompanyEntityCustomerSyncService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public const string DuplicateCustomerCodeMessage = "Customer code already exists. Choose a unique customer code.";

    public static string NormalizeCustomerCode(string value) => value.Trim().ToUpperInvariant();

    public async Task<bool> ValidateCustomerCodeAsync(
        CompanyEntity entity,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(entity.CustomerCode))
        {
            if (entity.CanBeCustomer)
            {
                return false;
            }
            if (entity.Id == 0)
            {
                entity.CustomerCode = null;
                return true;
            }
            entity.CustomerCode = await dbContext.Customers.AsNoTracking()
                .Where(customer => customer.CompanyEntityId == entity.Id)
                .Select(customer => customer.Code)
                .SingleOrDefaultAsync(cancellationToken);
            if (entity.CustomerCode == null)
            {
                return true;
            }
        }

        entity.CustomerCode = NormalizeCustomerCode(entity.CustomerCode);
        return !await dbContext.Customers.AsNoTracking().AnyAsync(customer =>
                   customer.Code.ToUpper() == entity.CustomerCode && customer.CompanyEntityId != entity.Id, cancellationToken) &&
               !await dbContext.CompanyEntities.AsNoTracking().AnyAsync(company =>
                   company.CustomerCode != null && company.CustomerCode.ToUpper() == entity.CustomerCode &&
                   company.Id != entity.Id, cancellationToken);
    }

    public async Task<Customer?> SynchronizeAsync(
        CompanyEntity entity,
        CancellationToken cancellationToken = default)
    {
        var customer = entity.Customer ?? (entity.Id == 0
            ? null
            : await dbContext.Customers.SingleOrDefaultAsync(
                value => value.CompanyEntityId == entity.Id, cancellationToken));

        if (!entity.CanBeCustomer)
        {
            if (customer != null)
            {
                SyncAuthoritativeFields(entity, customer);
                customer.IsActive = false;
            }
            return customer;
        }

        if (!await ValidateCustomerCodeAsync(entity, cancellationToken))
        {
            throw new InvalidOperationException(DuplicateCustomerCodeMessage);
        }

        customer ??= new Customer
        {
            Code = entity.CustomerCode!,
            LegalName = entity.CompanyName,
            CompanyEntity = entity
        };
        if (customer.Id == 0)
        {
            dbContext.Customers.Add(customer);
        }

        SyncAuthoritativeFields(entity, customer);
        customer.IsActive = entity.IsActive;
        return customer;
    }

    private static void SyncAuthoritativeFields(CompanyEntity entity, Customer customer)
    {
        customer.Code = entity.CustomerCode!;
        customer.LegalName = entity.CompanyName;
        customer.ShortName = string.IsNullOrWhiteSpace(entity.CompanyNameEnglish)
            ? null
            : entity.CompanyNameEnglish.Trim();
        customer.TaxIdentifier = entity.EntityCode;
        customer.RegisteredAddress = string.IsNullOrWhiteSpace(entity.RegisteredAddress)
            ? null
            : entity.RegisteredAddress.Trim();
        customer.BaseCurrency = entity.BaseCurrency;
        customer.UpdateTime = DateTime.UtcNow;
    }
}
