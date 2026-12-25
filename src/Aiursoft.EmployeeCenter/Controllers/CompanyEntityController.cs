using System.Data.Common;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CompanyEntityViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Aiursoft.EmployeeCenter.Services.Currencies;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
[LimitPerMin]
public class CompanyEntityController(
    EmployeeCenterDbContext dbContext,
    StorageService storageService,
    UserManager<User> userManager,
    LegacyCutoverPolicy cutoverPolicy,
    CompanyEntityCustomerSyncService customerSyncService,
    ILogger<CompanyEntityController> logger,
    CurrencyService currencyService) : Controller
{
    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Resources",
        CascadedLinksIcon = "briefcase",
        CascadedLinksOrder = 6,
        LinkText = "Companies and Contacts",
        LinkOrder = 1)]
    public async Task<IActionResult> Index(string? tab, string? role, string? keyword, int? companyEntityId, int page = 1)
    {
        if (!Request.Path.Equals("/CompanyEntity/Index", StringComparison.OrdinalIgnoreCase))
            return Redirect(Url.CompanyContactHub(tab, role, keyword, companyEntityId, page));

        tab = tab == "contacts" ? "contacts" : "companies";
        role = role is "own" or "customer" ? role : "all";
        keyword = keyword?.Trim();
        var model = new IndexViewModel
        {
            Tab = tab, Role = role, Keyword = keyword, CompanyEntityId = companyEntityId
        };
        const int pageSize = 25;
        if (tab == "contacts")
        {
            var query = dbContext.CustomerRelationships.AsNoTracking();
            if (companyEntityId.HasValue) query = query.Where(c => c.CompanyEntityId == companyEntityId);
            if (!string.IsNullOrEmpty(keyword))
                query = query.Where(c => c.Name.Contains(keyword) || (c.CompanyEntity != null && c.CompanyEntity.CompanyName.Contains(keyword)));
            model.TotalCount = await query.CountAsync();
            model.Page = Math.Clamp(page, 1, Math.Max(1, (model.TotalCount + pageSize - 1) / pageSize));
            model.Contacts = await query.Include(c => c.CompanyEntity).OrderBy(c => c.Name).ThenBy(c => c.Id)
                .Skip((model.Page - 1) * pageSize).Take(pageSize).ToListAsync();
        }
        else
        {
            var query = dbContext.CompanyEntities.AsNoTracking();
            if (role == "own") query = query.Where(c => c.CanOwnProjects);
            if (role == "customer") query = query.Where(c => c.CanBeCustomer);
            if (!string.IsNullOrEmpty(keyword))
                query = query.Where(c => c.CompanyName.Contains(keyword) ||
                    (c.CompanyNameEnglish != null && c.CompanyNameEnglish.Contains(keyword)) || c.EntityCode.Contains(keyword) ||
                    (c.CustomerCode != null && c.CustomerCode.Contains(keyword)));
            model.TotalCount = await query.CountAsync();
            model.Page = Math.Clamp(page, 1, Math.Max(1, (model.TotalCount + pageSize - 1) / pageSize));
            model.Entities = await query.OrderBy(c => c.CompanyName).ThenBy(c => c.Id)
                .Skip((model.Page - 1) * pageSize).Take(pageSize).ToListAsync();
        }
        return this.StackView(model);
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public IActionResult Manage(string? tab, string? role, string? keyword, int? companyEntityId, int page = 1)
        => Redirect(Url.CompanyContactHub(tab, role, keyword, companyEntityId, page));

    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var entity = await dbContext.CompanyEntities.FindAsync(id);
        if (entity == null)
        {
            return NotFound();
        }

        var servers = await dbContext.Servers
            .Where(s => s.CompanyEntityId == id)
            .OrderBy(s => s.Hostname)
            .ToListAsync();

        var intangibleAssets = await dbContext.IntangibleAssets
            .Where(a => a.CompanyEntityId == id)
            .OrderBy(a => a.Name)
            .ToListAsync();

        var signedEmployees = await dbContext.Users
            .Where(u => u.SigningEntityId == id)
            .OrderBy(u => u.DisplayName)
            .ToListAsync();

        var model = new DetailsViewModel
        {
            Entity = entity,
            Servers = servers,
            IntangibleAssets = intangibleAssets,
            SignedEmployees = signedEmployees,
            Contacts = await dbContext.CustomerRelationships.AsNoTracking().Where(c => c.CompanyEntityId == id).OrderBy(c => c.Name).ThenBy(c => c.Id).ToListAsync()
        };
        return this.StackView(model);
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Create()
    {
        ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync();
        return this.StackView(new CreateViewModel
        {
            CompanyName = string.Empty,
            EntityCode = string.Empty
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Create(CreateViewModel model)
    {
        ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(model.BaseCurrency);
        if (!ModelState.IsValid)
        {
            return this.StackView(model);
        }

        // Validate Organization Certificate (Strict Vault)
        if (!string.IsNullOrEmpty(model.OrganizationCertificatePath))
        {
            try
            {
                var physicalPath = storageService.GetFilePhysicalPath(model.OrganizationCertificatePath, isVault: true);
                if (!System.IO.File.Exists(physicalPath))
                {
                    ModelState.AddModelError(nameof(model.OrganizationCertificatePath), "File not found or lost. Please re-upload.");
                    return this.StackView(model);
                }
            }
            catch (ArgumentException)
            {
                return BadRequest();
            }
        }

        // Validate License (Dynamic)
        if (!string.IsNullOrEmpty(model.LicensePath))
        {
            try
            {
                bool isVault = model.LicensePath.StartsWith("company-certs");
                var physicalPath = storageService.GetFilePhysicalPath(model.LicensePath, isVault: isVault);
                if (!System.IO.File.Exists(physicalPath))
                {
                    ModelState.AddModelError(nameof(model.LicensePath), "File not found or lost. Please re-upload.");
                    return this.StackView(model);
                }
            }
            catch (ArgumentException)
            {
                return BadRequest();
            }
        }

        Normalize(model);
        try { model.BaseCurrency = await currencyService.RequireActiveAsync(model.BaseCurrency); }
        catch (InvalidOperationException exception)
        {
            ModelState.AddModelError(nameof(model.BaseCurrency), exception.Message);
            ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(model.BaseCurrency);
            return this.StackView(model);
        }
        var entity = new CompanyEntity
        {
            CompanyName = model.CompanyName,
            CompanyNameEnglish = model.CompanyNameEnglish,
            EntityCode = model.EntityCode,
            CINumber = model.CINumber,
            RegisteredAddress = model.RegisteredAddress,
            OfficeAddress = model.OfficeAddress,
            ZipCode = model.ZipCode,
            LegalRepresentative = model.LegalRepresentative,
            LegalRepresentativeLegalName = model.LegalRepresentativeLegalName,
            CompanyType = model.CompanyType,
            EstablishmentDate = model.EstablishmentDate,
            ExpiryDate = model.ExpiryDate,
            BankName = model.BankName,
            BankAccount = model.BankAccount,
            BankAccountName = model.BankAccountName,
            SwiftCode = model.SwiftCode,
            BankCode = model.BankCode,
            BankAddress = model.BankAddress,
            LogoPath = model.LogoPath,
            SealPath = model.SealPath,
            LicensePath = model.LicensePath,
            OrganizationCertificatePath = model.OrganizationCertificatePath,
            RegisteredCapital = model.RegisteredCapital,
            OperationStatus = model.OperationStatus,
            SCRLocation = model.SCRLocation,
            CompanySecretary = model.CompanySecretary,
            BaseCurrency = model.BaseCurrency,
            CustomerCode = model.CustomerCode,
            CanOwnProjects = model.CanOwnProjects,
            CanBeCustomer = model.CanBeCustomer,
            IsActive = model.IsActive,
            CreateLedger = model.CreateLedger
        };

        if (!await customerSyncService.ValidateCustomerCodeAsync(entity))
        {
            ModelState.AddModelError(nameof(model.CustomerCode), CompanyEntityCustomerSyncService.DuplicateCustomerCodeMessage);
            return this.StackView(model);
        }

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync()
            : null;
        dbContext.CompanyEntities.Add(entity);
        await customerSyncService.SynchronizeAsync(entity);

        var user = await userManager.GetUserAsync(User);
        var log = new CompanyEntityLog
        {
            CompanyEntity = entity,
            UserId = user!.Id,
            Action = "Create",
            Details = JsonConvert.SerializeObject(model),
            Snapshot = JsonConvert.SerializeObject(entity, new JsonSerializerSettings
            {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore
            })
        };
        dbContext.CompanyEntityLogs.Add(log);
        try
        {
            await dbContext.SaveChangesAsync();
            if (transaction != null) await transaction.CommitAsync();
        }
        catch (DbUpdateException)
        {
            if (transaction != null) await transaction.RollbackAsync();
            ModelState.AddModelError(nameof(model.CustomerCode), CompanyEntityCustomerSyncService.DuplicateCustomerCodeMessage);
            return this.StackView(model);
        }

        return Redirect(Url.CompanyContactHub());
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Edit(int id)
    {
        var entity = await dbContext.CompanyEntities.FindAsync(id);
        if (entity == null)
        {
            return NotFound();
        }

        ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(entity.BaseCurrency);
        var model = new EditViewModel
        {
            Id = entity.Id,
            CompanyName = entity.CompanyName,
            CompanyNameEnglish = entity.CompanyNameEnglish,
            EntityCode = entity.EntityCode,
            CINumber = entity.CINumber,
            RegisteredAddress = entity.RegisteredAddress,
            OfficeAddress = entity.OfficeAddress,
            ZipCode = entity.ZipCode,
            LegalRepresentative = entity.LegalRepresentative,
            LegalRepresentativeLegalName = entity.LegalRepresentativeLegalName,
            CompanyType = entity.CompanyType,
            EstablishmentDate = entity.EstablishmentDate,
            ExpiryDate = entity.ExpiryDate,
            BankName = entity.BankName,
            BankAccount = entity.BankAccount,
            BankAccountName = entity.BankAccountName,
            SwiftCode = entity.SwiftCode,
            BankCode = entity.BankCode,
            BankAddress = entity.BankAddress,
            LogoPath = entity.LogoPath,
            SealPath = entity.SealPath,
            LicensePath = entity.LicensePath,
            OrganizationCertificatePath = entity.OrganizationCertificatePath,
            RegisteredCapital = entity.RegisteredCapital,
            OperationStatus = entity.OperationStatus,
            SCRLocation = entity.SCRLocation,
            CompanySecretary = entity.CompanySecretary,
            BaseCurrency = entity.BaseCurrency,
            CustomerCode = entity.CustomerCode,
            CanOwnProjects = entity.CanOwnProjects,
            CanBeCustomer = entity.CanBeCustomer,
            IsActive = entity.IsActive,
            CreateLedger = entity.CreateLedger
        };

        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Edit(EditViewModel model)
    {
        ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(model.BaseCurrency);
        if (!ModelState.IsValid)
        {
            return this.StackView(model);
        }

        // Validate Organization Certificate (Strict Vault)
        if (!string.IsNullOrEmpty(model.OrganizationCertificatePath))
        {
            try
            {
                var physicalPath = storageService.GetFilePhysicalPath(model.OrganizationCertificatePath, isVault: true);
                if (!System.IO.File.Exists(physicalPath))
                {
                    ModelState.AddModelError(nameof(model.OrganizationCertificatePath), "File not found or lost. Please re-upload.");
                    return this.StackView(model);
                }
            }
            catch (ArgumentException)
            {
                return BadRequest();
            }
        }

        // Validate License (Dynamic)
        if (!string.IsNullOrEmpty(model.LicensePath))
        {
            try
            {
                bool isVault = model.LicensePath.StartsWith("company-certs");
                var physicalPath = storageService.GetFilePhysicalPath(model.LicensePath, isVault: isVault);
                if (!System.IO.File.Exists(physicalPath))
                {
                    ModelState.AddModelError(nameof(model.LicensePath), "File not found or lost. Please re-upload.");
                    return this.StackView(model);
                }
            }
            catch (ArgumentException)
            {
                return BadRequest();
            }
        }

        var entity = await dbContext.CompanyEntities.FindAsync(model.Id);
        if (entity == null)
        {
            return NotFound();
        }

        Normalize(model);
        try { model.BaseCurrency = await currencyService.RequireActiveOrUnchangedAsync(model.BaseCurrency, entity.BaseCurrency); }
        catch (InvalidOperationException exception)
        {
            ModelState.AddModelError(nameof(model.BaseCurrency), exception.Message);
            ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(entity.BaseCurrency);
            return this.StackView(model);
        }
        var oldSnapshot = JsonConvert.SerializeObject(entity, new JsonSerializerSettings
        {
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore
        });

        entity.CompanyName = model.CompanyName;
        entity.CompanyNameEnglish = model.CompanyNameEnglish;
        entity.EntityCode = model.EntityCode;
        entity.CINumber = model.CINumber;
        entity.RegisteredAddress = model.RegisteredAddress;
        entity.OfficeAddress = model.OfficeAddress;
        entity.ZipCode = model.ZipCode;
        entity.LegalRepresentative = model.LegalRepresentative;
        entity.LegalRepresentativeLegalName = model.LegalRepresentativeLegalName;
        entity.CompanyType = model.CompanyType;
        entity.EstablishmentDate = model.EstablishmentDate;
        entity.ExpiryDate = model.ExpiryDate;
        entity.BankName = model.BankName;
        entity.BankAccount = model.BankAccount;
        entity.BankAccountName = model.BankAccountName;
        entity.SwiftCode = model.SwiftCode;
        entity.BankCode = model.BankCode;
        entity.BankAddress = model.BankAddress;
        entity.LogoPath = model.LogoPath;
        entity.SealPath = model.SealPath;
        entity.LicensePath = model.LicensePath;
        entity.OrganizationCertificatePath = model.OrganizationCertificatePath;
        entity.RegisteredCapital = model.RegisteredCapital;
        entity.OperationStatus = model.OperationStatus;
        entity.SCRLocation = model.SCRLocation;
        entity.CompanySecretary = model.CompanySecretary;
        entity.BaseCurrency = model.BaseCurrency;
        entity.CustomerCode = model.CustomerCode;
        entity.CanOwnProjects = model.CanOwnProjects;
        entity.CanBeCustomer = model.CanBeCustomer;
        entity.IsActive = model.IsActive;
        entity.CreateLedger = model.CreateLedger;
        entity.UpdateTime = DateTime.UtcNow;

        if (!await customerSyncService.ValidateCustomerCodeAsync(entity))
        {
            ModelState.AddModelError(nameof(model.CustomerCode), CompanyEntityCustomerSyncService.DuplicateCustomerCodeMessage);
            return this.StackView(model);
        }

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync()
            : null;
        await customerSyncService.SynchronizeAsync(entity);

        var user = await userManager.GetUserAsync(User);
        var log = new CompanyEntityLog
        {
            CompanyEntityId = entity.Id,
            UserId = user!.Id,
            Action = "Update",
            Details = $"From: {oldSnapshot} To: {JsonConvert.SerializeObject(entity, new JsonSerializerSettings { ReferenceLoopHandling = ReferenceLoopHandling.Ignore })}",
            Snapshot = JsonConvert.SerializeObject(entity, new JsonSerializerSettings
            {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore
            })
        };
        dbContext.CompanyEntityLogs.Add(log);
        try
        {
            await dbContext.SaveChangesAsync();
            if (transaction != null) await transaction.CommitAsync();
        }
        catch (DbUpdateException)
        {
            if (transaction != null) await transaction.RollbackAsync();
            ModelState.AddModelError(nameof(model.CustomerCode), CompanyEntityCustomerSyncService.DuplicateCustomerCodeMessage);
            return this.StackView(model);
        }

        return Redirect(Url.CompanyContactHub());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await dbContext.CompanyEntities.FindAsync(id);
        if (entity == null)
        {
            return NotFound();
        }

        if (!await cutoverPolicy.AreWritesEnabledAsync(LegacyMigrationSourceKind.CollectionRecord) &&
            await dbContext.CollectionChannels.AsNoTracking().AnyAsync(channel => channel.PayerId == id || channel.PayeeId == id))
        {
            return Conflict("This company is referenced by frozen legacy collection data and cannot be deleted.");
        }

        var dependencies = await GetRequiredDependencyCountsAsync(id);
        var customerAdapter = await dbContext.Customers.SingleOrDefaultAsync(customer => customer.CompanyEntityId == id);
        if (customerAdapter != null)
        {
            dependencies.AddRange(await GetCustomerDependencyCountsAsync(customerAdapter.Id));
        }

        if (dependencies.Count > 0)
        {
            return await CompanyDeletionErrorAsync(
                $"Cannot delete this company entity because it is referenced by: {string.Join(", ", dependencies)}. Please delete or reassign these references first.");
        }

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync()
            : null;
        try
        {
            if (customerAdapter != null)
            {
                dbContext.Customers.Remove(customerAdapter);
            }

            var servers = await dbContext.Servers.Where(server => server.CompanyEntityId == id).ToListAsync();
            foreach (var server in servers) server.CompanyEntityId = null;

            var assets = await dbContext.Assets.Where(asset => asset.CompanyEntityId == id).ToListAsync();
            foreach (var asset in assets) asset.CompanyEntityId = null;

            var intangibleAssets = await dbContext.IntangibleAssets.Where(asset => asset.CompanyEntityId == id).ToListAsync();
            foreach (var asset in intangibleAssets) asset.CompanyEntityId = null;

            var relationships = await dbContext.CustomerRelationships.Where(relationship => relationship.CompanyEntityId == id).ToListAsync();
            foreach (var relationship in relationships) relationship.CompanyEntityId = null;

            var users = await dbContext.Users.Where(candidate => candidate.SigningEntityId == id).ToListAsync();
            foreach (var affectedUser in users) affectedUser.SigningEntityId = null;

            var services = await dbContext.Services.Where(service => service.OwnerId == id).ToListAsync();
            foreach (var service in services) service.OwnerId = null;

            var logs = await dbContext.CompanyEntityLogs.Where(log => log.CompanyEntityId == id).ToListAsync();
            dbContext.CompanyEntityLogs.RemoveRange(logs);

            var user = await userManager.GetUserAsync(User);
            var deletionLog = new CompanyEntityLog
            {
                CompanyEntityId = null,
                UserId = user!.Id,
                Action = "Delete",
                Details = $"Deleted company entity: {entity.CompanyName} (ID: {id})",
                Snapshot = JsonConvert.SerializeObject(entity, new JsonSerializerSettings
                {
                    ReferenceLoopHandling = ReferenceLoopHandling.Ignore
                })
            };
            dbContext.CompanyEntityLogs.Add(deletionLog);
            dbContext.CompanyEntities.Remove(entity);

            await dbContext.SaveChangesAsync();
            if (transaction != null) await transaction.CommitAsync();
            return Redirect(Url.CompanyContactHub());
        }
        catch (Exception exception) when (exception is DbUpdateException or DbException or InvalidOperationException)
        {
            try
            {
                if (transaction != null) await transaction.RollbackAsync();
            }
            catch (Exception rollbackException)
            {
                logger.LogWarning(rollbackException, "Failed to roll back company entity deletion {CompanyEntityId}.", id);
            }

            logger.LogWarning(exception, "Failed to delete company entity {CompanyEntityId}.", id);
            dbContext.ChangeTracker.Clear();
            return await CompanyDeletionErrorAsync(
                "The company entity could not be deleted because its references changed or the database rejected the operation. Please refresh and try again.",
                StatusCodes.Status409Conflict);
        }
    }

    private async Task<List<string>> GetRequiredDependencyCountsAsync(int companyEntityId)
    {
        var dependencies = new List<string>();
        AddDependency(dependencies, await dbContext.Projects.CountAsync(project => project.OwningCompanyEntityId == companyEntityId), "owning projects");
        AddDependency(dependencies, await dbContext.CostObjects.CountAsync(costObject => costObject.CompanyEntityId == companyEntityId), "cost objects");
        AddDependency(dependencies, await dbContext.ExpenseClaims.CountAsync(claim => claim.CompanyEntityId == companyEntityId), "expense claims");
        AddDependency(dependencies, await dbContext.ExpenseDetailDefinitions.CountAsync(definition => definition.CompanyEntityId == companyEntityId), "expense detail definitions");
        AddDependency(dependencies, await dbContext.ExpenseStandards.CountAsync(standard => standard.CompanyEntityId == companyEntityId), "expense standards");
        AddDependency(dependencies, await dbContext.SalesContracts.CountAsync(contract => contract.SellerCompanyEntityId == companyEntityId), "sales contracts as seller");
        AddDependency(dependencies, await dbContext.SalesInvoices.CountAsync(invoice => invoice.SellerCompanyEntityId == companyEntityId), "sales invoices as seller");
        AddDependency(dependencies, await dbContext.Receipts.CountAsync(receipt => receipt.CompanyEntityId == companyEntityId), "receipts for company");
        AddDependency(dependencies, await dbContext.Payments.CountAsync(payment => payment.CompanyEntityId == companyEntityId), "payments for company");
        AddDependency(dependencies, await dbContext.PurchaseContracts.CountAsync(contract => contract.BuyerCompanyEntityId == companyEntityId), "purchase contracts as buyer");
        AddDependency(dependencies, await dbContext.PurchaseOrders.CountAsync(order => order.BuyerCompanyEntityId == companyEntityId), "purchase orders as buyer");
        AddDependency(dependencies, await dbContext.Payables.CountAsync(payable => payable.BuyerCompanyEntityId == companyEntityId), "payables as buyer");
        AddDependency(dependencies, await dbContext.FinanceAccounts.CountAsync(account => account.CompanyEntityId == companyEntityId), "finance accounts (Ledger)");
        AddDependency(dependencies, await dbContext.CollectionChannels.CountAsync(channel => channel.PayerId == companyEntityId), "collection channels as payer");
        AddDependency(dependencies, await dbContext.CollectionChannels.CountAsync(channel => channel.PayeeId == companyEntityId), "collection channels as payee");
        return dependencies;
    }

    private async Task<List<string>> GetCustomerDependencyCountsAsync(int customerId)
    {
        var dependencies = new List<string>();
        AddDependency(dependencies, await dbContext.Projects.CountAsync(project => project.CustomerId == customerId), "projects as customer");
        AddDependency(dependencies, await dbContext.SalesContracts.CountAsync(contract => contract.CustomerId == customerId), "sales contracts as customer");
        AddDependency(dependencies, await dbContext.SalesInvoices.CountAsync(invoice => invoice.CustomerId == customerId), "sales invoices as customer");
        AddDependency(dependencies, await dbContext.Receivables.CountAsync(receivable => receivable.CustomerId == customerId), "receivables as customer");
        AddDependency(dependencies, await dbContext.Receipts.CountAsync(receipt => receipt.CustomerId == customerId), "receipts as customer");
        return dependencies;
    }

    private async Task<IActionResult> CompanyDeletionErrorAsync(string message, int? statusCode = null)
    {
        ModelState.AddModelError(string.Empty, message);
        if (statusCode.HasValue) Response.StatusCode = statusCode.Value;
        var entities = await dbContext.CompanyEntities
            .AsNoTracking()
            .OrderByDescending(entity => entity.CreationTime)
            .ToListAsync();
        return this.StackView(new IndexViewModel { Entities = entities }, "Index");
    }

    private static void AddDependency(ICollection<string> dependencies, int count, string label)
    {
        if (count > 0) dependencies.Add($"{count} {label}");
    }

    private static void Normalize(CreateViewModel model)
    {
        model.CompanyName = model.CompanyName.Trim();
        model.CompanyNameEnglish = string.IsNullOrWhiteSpace(model.CompanyNameEnglish) ? null : model.CompanyNameEnglish.Trim();
        model.EntityCode = model.EntityCode.Trim();
        model.BaseCurrency = model.BaseCurrency.Trim().ToUpperInvariant();
        model.CustomerCode = string.IsNullOrWhiteSpace(model.CustomerCode)
            ? null
            : CompanyEntityCustomerSyncService.NormalizeCustomerCode(model.CustomerCode);
    }
}
