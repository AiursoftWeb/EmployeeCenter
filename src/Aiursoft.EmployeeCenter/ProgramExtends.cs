using Aiursoft.EmployeeCenter.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.FileStorage;

namespace Aiursoft.EmployeeCenter;

public static class ProgramExtends
{
    private static async Task<bool> ShouldSeedAsync(EmployeeCenterDbContext dbContext)
    {
        var haveUsers = await dbContext.Users.AnyAsync();
        var haveRoles = await dbContext.Roles.AnyAsync();
        return !haveUsers && !haveRoles;
    }

    public static Task<IHost> CopyAvatarFileAsync(this IHost host)
    {
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var storageService = services.GetRequiredService<StorageService>();
        var logger = services.GetRequiredService<ILogger<Program>>();
        var avatarFilePath = Path.Combine(host.Services.GetRequiredService<IHostEnvironment>().ContentRootPath,
            "wwwroot", "images", "default-avatar.jpg");
        var physicalPath = storageService.GetFilePhysicalPath(User.DefaultAvatarPath);
        if (!File.Exists(avatarFilePath))
        {
            logger.LogWarning("Avatar file does not exist. Skip copying.");
            return Task.FromResult(host);
        }

        if (File.Exists(physicalPath))
        {
            logger.LogInformation("Avatar file already exists. Skip copying.");
            return Task.FromResult(host);
        }

        if (!Directory.Exists(Path.GetDirectoryName(physicalPath)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(physicalPath)!);
        }

        File.Copy(avatarFilePath, physicalPath);
        logger.LogInformation("Avatar file copied to {Path}", physicalPath);
        return Task.FromResult(host);
    }

    public static async Task<IHost> SeedAsync(this IHost host)
    {
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<EmployeeCenterDbContext>();
        var logger = services.GetRequiredService<ILogger<Program>>();

        if (await ShouldSeedAsync(db))
        {
            var configuration = services.GetRequiredService<IConfiguration>();
            var credentials = BootstrapAdministratorSettings.FromConfiguration(configuration);
            await BootstrapAdministratorAsync(services, db, credentials);
            logger.LogInformation("Initialized the first administrator.");
        }

        var settingsService = services.GetRequiredService<GlobalSettingsService>();
        await settingsService.SeedSettingsAsync();
        await SeedCurrencyMasterDataAsync(db);
        await SeedProjectMasterDataAsync(db);
        return host;
    }

    private static async Task BootstrapAdministratorAsync(
        IServiceProvider services,
        EmployeeCenterDbContext db,
        BootstrapAdministratorSettings credentials)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable)
            : null;
        // Another instance may have initialized Identity between the first check and opening the transaction.
        if (!await ShouldSeedAsync(db)) return;

        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        var user = new User
        {
            UserName = credentials.UserName,
            DisplayName = "Super Administrator",
            Email = credentials.Email,
            AvatarRelativePath = User.DefaultAvatarPath
        };
        var created = await userManager.CreateAsync(user, credentials.Password);
        if (!created.Succeeded)
        {
            // Identity validation errors may contain the configured identity. Do not expose them.
            throw new InvalidOperationException("Unable to create the first administrator. Check the bootstrap configuration against the Identity account and password requirements.");
        }

        var role = new IdentityRole("Administrators");
        RequireBootstrapSuccess(await roleManager.CreateAsync(role));
        foreach (var permission in AppPermissions.GetAllPermissions())
        {
            if (permission.Key == AppPermissionNames.CanCorrectLegacyPurchaseContracts) continue;
            RequireBootstrapSuccess(await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, permission.Key)));
        }
        RequireBootstrapSuccess(await userManager.AddToRoleAsync(user, role.Name!));
        if (transaction != null) await transaction.CommitAsync();
    }

    private static void RequireBootstrapSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Unable to configure the first administrator role.");
        }
    }

    private static async Task SeedCurrencyMasterDataAsync(EmployeeCenterDbContext db)
    {
        var initial = new (string Code, string Name, string Symbol, int DecimalPlaces, int Order)[]
        {
            ("CNY", "Chinese Yuan", "¥", 2, 10),
            ("USD", "US Dollar", "$", 2, 20),
            ("HKD", "Hong Kong Dollar", "HK$", 2, 30),
            ("EUR", "Euro", "€", 2, 40),
            ("GBP", "Pound Sterling", "£", 2, 50),
            ("JPY", "Japanese Yen", "¥", 0, 60)
        };
        var existing = await db.CurrencyDefinitions.Select(currency => currency.Code).ToHashSetAsync();
        foreach (var currency in initial.Where(currency => !existing.Contains(currency.Code)))
        {
            db.CurrencyDefinitions.Add(new CurrencyDefinition
            {
                Code = currency.Code,
                Name = currency.Name,
                Symbol = currency.Symbol,
                DecimalPlaces = currency.DecimalPlaces,
                DisplayOrder = currency.Order,
                IsActive = true,
                CreatedByDisplayName = "System seed",
                UpdatedByDisplayName = "System seed"
            });
        }
        await db.SaveChangesAsync();
    }

    private static async Task SeedProjectMasterDataAsync(EmployeeCenterDbContext db)
    {
        var customer = await db.Customers.Include(value => value.CompanyEntity)
            .SingleOrDefaultAsync(value => value.Code == Customer.InternalCustomerCode);
        var company = customer?.CompanyEntity ?? await db.CompanyEntities
            .SingleOrDefaultAsync(value => value.CustomerCode == Customer.InternalCustomerCode);

        if (company == null)
        {
            company = new CompanyEntity
            {
                CompanyName = Customer.InternalCustomerName,
                CompanyNameEnglish = "Aiursoft Internal",
                EntityCode = Customer.InternalCustomerCode,
                CustomerCode = Customer.InternalCustomerCode,
                BaseCurrency = "CNY",
                CanBeCustomer = true,
                CanOwnProjects = true,
                IsActive = true
            };
            db.CompanyEntities.Add(company);
        }
        else
        {
            company.CustomerCode = Customer.InternalCustomerCode;
            company.CanBeCustomer = true;
            company.CanOwnProjects = true;
            company.IsActive = true;
        }

        if (customer == null)
        {
            customer = new Customer
            {
                Code = Customer.InternalCustomerCode,
                LegalName = company.CompanyName,
                ShortName = company.CompanyNameEnglish,
                TaxIdentifier = company.EntityCode,
                RegisteredAddress = company.RegisteredAddress,
                BaseCurrency = company.BaseCurrency,
                IsInternal = true,
                IsActive = true,
                CompanyEntity = company
            };
            db.Customers.Add(customer);
        }
        else
        {
            customer.CompanyEntity = company;
            customer.LegalName = company.CompanyName;
            customer.ShortName = company.CompanyNameEnglish;
            customer.TaxIdentifier = company.EntityCode;
            customer.RegisteredAddress = company.RegisteredAddress;
            customer.BaseCurrency = company.BaseCurrency;
            customer.IsInternal = true;
            customer.IsActive = true;
        }

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (!await db.Customers.AnyAsync(value => value.Code == Customer.InternalCustomerCode && value.CompanyEntityId != null))
            {
                throw;
            }
        }
    }
}
