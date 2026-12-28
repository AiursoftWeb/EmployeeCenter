using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/company-entities")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class CompanyEntitiesApiController(
    EmployeeCenterDbContext dbContext,
    StorageService storageService,
    IAuthorizationService authorizationService,
    UserManager<User> userManager) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var canManage = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageCompanyEntities)).Succeeded;
        var entities = await dbContext.CompanyEntities
            .AsNoTracking()
            .OrderByDescending(e => e.CreationTime)
            .ToListAsync();

        return this.Protocol(new ListCompanyEntitiesResponse
        {
            Code = Code.ResultShown,
            Message = "Company entities retrieved.",
            Entities = entities.Select(e => ToDto(e, canManage)).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);
        if (entity == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Company entity #{id} was not found."
            });
        }

        var canManage = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageCompanyEntities)).Succeeded;
        var canViewInfra = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewInfrastructure)).Succeeded;

        var signedEmployeesCount = await dbContext.Users.CountAsync(u => u.SigningEntityId == id);
        var intangibleAssetsCount = await dbContext.IntangibleAssets.CountAsync(a => a.CompanyEntityId == id);
        int? serversCount = canViewInfra ? await dbContext.Servers.CountAsync(s => s.CompanyEntityId == id) : null;

        return this.Protocol(new CompanyEntityResponse
        {
            Code = Code.ResultShown,
            Message = "Company entity retrieved.",
            Entity = ToDto(entity, canManage),
            SignedEmployeesCount = signedEmployeesCount,
            IntangibleAssetsCount = intangibleAssetsCount,
            ServersCount = serversCount
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Create([FromBody] SaveCompanyEntityRequest request)
    {
        var fileError = ValidateEntityFilePaths(request);
        if (fileError != null)
        {
            return this.InvalidInput(fileError);
        }

        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var entity = new CompanyEntity
        {
            CompanyName = request.CompanyName.Trim(),
            CompanyNameEnglish = TrimOrNull(request.CompanyNameEnglish),
            EntityCode = request.EntityCode.Trim(),
            CINumber = TrimOrNull(request.CINumber),
            RegisteredAddress = TrimOrNull(request.RegisteredAddress),
            OfficeAddress = TrimOrNull(request.OfficeAddress),
            ZipCode = TrimOrNull(request.ZipCode),
            LegalRepresentative = TrimOrNull(request.LegalRepresentative),
            LegalRepresentativeLegalName = TrimOrNull(request.LegalRepresentativeLegalName),
            CompanyType = TrimOrNull(request.CompanyType),
            EstablishmentDate = request.EstablishmentDate,
            ExpiryDate = request.ExpiryDate,
            BankName = TrimOrNull(request.BankName),
            BankAccount = TrimOrNull(request.BankAccount),
            BankAccountName = TrimOrNull(request.BankAccountName),
            SwiftCode = TrimOrNull(request.SwiftCode),
            BankCode = TrimOrNull(request.BankCode),
            BankAddress = TrimOrNull(request.BankAddress),
            LogoPath = TrimOrNull(request.LogoPath),
            SealPath = TrimOrNull(request.SealPath),
            LicensePath = TrimOrNull(request.LicensePath),
            OrganizationCertificatePath = TrimOrNull(request.OrganizationCertificatePath),
            RegisteredCapital = TrimOrNull(request.RegisteredCapital),
            OperationStatus = TrimOrNull(request.OperationStatus),
            SCRLocation = TrimOrNull(request.SCRLocation),
            CompanySecretary = TrimOrNull(request.CompanySecretary),
            BaseCurrency = string.IsNullOrWhiteSpace(request.BaseCurrency) ? "CNY" : request.BaseCurrency.Trim(),
            CreateLedger = request.CreateLedger,
            LockedBeforeDate = request.LockedBeforeDate.HasValue
                ? Services.LedgerAuditHelper.NormalizeUtc(request.LockedBeforeDate.Value)
                : null
        };

        dbContext.CompanyEntities.Add(entity);
        await dbContext.SaveChangesAsync();

        dbContext.CompanyEntityLogs.Add(new CompanyEntityLog
        {
            CompanyEntityId = entity.Id,
            UserId = user.Id,
            Action = "Create",
            Details = JsonConvert.SerializeObject(request),
            Snapshot = JsonConvert.SerializeObject(entity)
        });
        await dbContext.SaveChangesAsync();

        return this.Protocol(new CompanyEntityResponse
        {
            Code = Code.JobDone,
            Message = $"Company entity #{entity.Id} created.",
            Entity = ToDto(entity, canManage: true)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Update(int id, [FromBody] SaveCompanyEntityRequest request)
    {
        var fileError = ValidateEntityFilePaths(request);
        if (fileError != null)
        {
            return this.InvalidInput(fileError);
        }

        var entity = await dbContext.CompanyEntities.FindAsync(id);
        if (entity == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Company entity #{id} was not found."
            });
        }

        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var oldSnapshot = JsonConvert.SerializeObject(entity);

        entity.CompanyName = request.CompanyName.Trim();
        entity.CompanyNameEnglish = TrimOrNull(request.CompanyNameEnglish);
        entity.EntityCode = request.EntityCode.Trim();
        entity.CINumber = TrimOrNull(request.CINumber);
        entity.RegisteredAddress = TrimOrNull(request.RegisteredAddress);
        entity.OfficeAddress = TrimOrNull(request.OfficeAddress);
        entity.ZipCode = TrimOrNull(request.ZipCode);
        entity.LegalRepresentative = TrimOrNull(request.LegalRepresentative);
        entity.LegalRepresentativeLegalName = TrimOrNull(request.LegalRepresentativeLegalName);
        entity.CompanyType = TrimOrNull(request.CompanyType);
        entity.EstablishmentDate = request.EstablishmentDate;
        entity.ExpiryDate = request.ExpiryDate;
        entity.BankName = TrimOrNull(request.BankName);
        entity.BankAccount = TrimOrNull(request.BankAccount);
        entity.BankAccountName = TrimOrNull(request.BankAccountName);
        entity.SwiftCode = TrimOrNull(request.SwiftCode);
        entity.BankCode = TrimOrNull(request.BankCode);
        entity.BankAddress = TrimOrNull(request.BankAddress);
        entity.LogoPath = TrimOrNull(request.LogoPath);
        entity.SealPath = TrimOrNull(request.SealPath);
        entity.LicensePath = TrimOrNull(request.LicensePath);
        entity.OrganizationCertificatePath = TrimOrNull(request.OrganizationCertificatePath);
        entity.RegisteredCapital = TrimOrNull(request.RegisteredCapital);
        entity.OperationStatus = TrimOrNull(request.OperationStatus);
        entity.SCRLocation = TrimOrNull(request.SCRLocation);
        entity.CompanySecretary = TrimOrNull(request.CompanySecretary);
        entity.BaseCurrency = string.IsNullOrWhiteSpace(request.BaseCurrency) ? "CNY" : request.BaseCurrency.Trim();
        entity.CreateLedger = request.CreateLedger;
        entity.LockedBeforeDate = request.LockedBeforeDate.HasValue
            ? Services.LedgerAuditHelper.NormalizeUtc(request.LockedBeforeDate.Value)
            : null;
        entity.UpdateTime = DateTime.UtcNow;

        dbContext.CompanyEntityLogs.Add(new CompanyEntityLog
        {
            CompanyEntityId = entity.Id,
            UserId = user.Id,
            Action = "Update",
            Details = JsonConvert.SerializeObject(new { Old = oldSnapshot, New = request }),
            Snapshot = JsonConvert.SerializeObject(entity)
        });
        await dbContext.SaveChangesAsync();

        return this.Protocol(new CompanyEntityResponse
        {
            Code = Code.JobDone,
            Message = $"Company entity #{entity.Id} updated.",
            Entity = ToDto(entity, canManage: true)
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await dbContext.CompanyEntities.FindAsync(id);
        if (entity == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Company entity #{id} was not found."
            });
        }

        if (await dbContext.Users.AnyAsync(u => u.SigningEntityId == id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Cannot delete company entity because it is assigned to one or more employees."
            });
        }

        if (await dbContext.Servers.AnyAsync(s => s.CompanyEntityId == id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Cannot delete company entity because it is linked to one or more servers."
            });
        }

        if (await dbContext.IntangibleAssets.AnyAsync(a => a.CompanyEntityId == id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Cannot delete company entity because it is linked to one or more intangible assets."
            });
        }

        if (await dbContext.FinanceAccounts.AnyAsync(a => a.CompanyEntityId == id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Cannot delete company entity because it has associated finance accounts."
            });
        }

        if (await dbContext.CollectionChannels.AnyAsync(c => c.PayerId == id || c.PayeeId == id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Cannot delete company entity because it is referenced by collection channels."
            });
        }

        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var snapshot = JsonConvert.SerializeObject(entity);
        dbContext.CompanyEntities.Remove(entity);
        dbContext.CompanyEntityLogs.Add(new CompanyEntityLog
        {
            CompanyEntityId = null,
            UserId = user.Id,
            Action = "Delete",
            Details = $"Deleted company entity {entity.CompanyName} (ID: {entity.Id})",
            Snapshot = snapshot
        });
        await dbContext.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Company entity #{id} deleted."
        });
    }

    [HttpGet("{id:int}/logs")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> Logs(int id)
    {
        var logs = await dbContext.CompanyEntityLogs
            .AsNoTracking()
            .Include(l => l.User)
            .Where(l => l.CompanyEntityId == id)
            .OrderByDescending(l => l.LogTime)
            .Take(100)
            .ToListAsync();

        return this.Protocol(new CompanyEntityLogsResponse
        {
            Code = Code.ResultShown,
            Message = "Company entity logs retrieved.",
            Logs = logs.Select(l => new CompanyEntityLogDto
            {
                Id = l.Id,
                CompanyEntityId = l.CompanyEntityId,
                UserId = l.UserId,
                UserName = l.User?.UserName,
                UserDisplayName = l.User?.DisplayName,
                LogTime = l.LogTime,
                Action = l.Action,
                Details = l.Details
            }).ToList()
        });
    }

    [HttpGet("invoice-draft")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCompanyEntities)]
    public async Task<IActionResult> InvoiceDraft([FromQuery] int sellerId, [FromQuery] int? buyerId)
    {
        var seller = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == sellerId);
        if (seller == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Seller company entity #{sellerId} was not found."
            });
        }

        CompanyEntity? buyer = null;
        if (buyerId.HasValue)
        {
            buyer = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == buyerId.Value);
            if (buyer == null)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"Buyer company entity #{buyerId.Value} was not found."
                });
            }
        }

        var sellerName = string.IsNullOrWhiteSpace(seller.CompanyNameEnglish) ? seller.CompanyName : seller.CompanyNameEnglish;
        var buyerName = buyer == null
            ? null
            : string.IsNullOrWhiteSpace(buyer.CompanyNameEnglish) ? buyer.CompanyName : buyer.CompanyNameEnglish;

        return this.Protocol(new InvoiceDraftResponse
        {
            Code = Code.ResultShown,
            Message = "Invoice draft prepared.",
            SellerId = seller.Id,
            SellerName = sellerName,
            SellerAddress = seller.RegisteredAddress ?? seller.OfficeAddress,
            SellerEntityCode = seller.EntityCode,
            SellerContact = seller.LegalRepresentative,
            BuyerId = buyer?.Id,
            BuyerName = buyerName,
            BuyerAddress = buyer?.RegisteredAddress ?? buyer?.OfficeAddress,
            BuyerEntityCode = buyer?.CINumber ?? buyer?.EntityCode,
            BuyerContact = buyer?.LegalRepresentative,
            InvoiceNo = $"INV-{DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-001",
            Date = DateTime.UtcNow.Date,
            Currency = seller.BaseCurrency,
            BankName = seller.BankName,
            BankAccount = seller.BankAccount,
            BankAccountName = string.IsNullOrWhiteSpace(seller.BankAccountName) ? sellerName : seller.BankAccountName,
            SwiftCode = seller.SwiftCode,
            BankAddress = seller.BankAddress,
            Items =
            [
                new InvoiceDraftItemDto
                {
                    Description = "Professional Services",
                    Quantity = 1,
                    UnitPrice = 0
                }
            ]
        });
    }

    private string? ValidateEntityFilePaths(SaveCompanyEntityRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.LogoPath) && !request.LogoPath.Trim().StartsWith("companyfiles/", StringComparison.Ordinal))
        {
            return "LogoPath must start with 'companyfiles/'. Upload first using purpose 'company-file'.";
        }

        if (!string.IsNullOrWhiteSpace(request.SealPath) && !request.SealPath.Trim().StartsWith("companyfiles/", StringComparison.Ordinal))
        {
            return "SealPath must start with 'companyfiles/'. Upload first using purpose 'company-file'.";
        }

        if (!string.IsNullOrWhiteSpace(request.OrganizationCertificatePath))
        {
            var path = request.OrganizationCertificatePath.Trim();
            if (!path.StartsWith("company-certs/", StringComparison.Ordinal))
            {
                return "OrganizationCertificatePath must start with 'company-certs/'. Upload first using purpose 'company-cert'.";
            }

            var err = ValidatePhysicalFileExists(path, isVault: true, nameof(request.OrganizationCertificatePath));
            if (err != null) return err;
        }

        if (!string.IsNullOrWhiteSpace(request.LicensePath))
        {
            var path = request.LicensePath.Trim();
            if (!path.StartsWith("company-certs/", StringComparison.Ordinal) &&
                !path.StartsWith("companyfiles/", StringComparison.Ordinal))
            {
                return "LicensePath must start with 'company-certs/' or 'companyfiles/'. Upload first using purpose 'company-cert'.";
            }

            var isVault = path.StartsWith("company-certs/", StringComparison.Ordinal);
            var err = ValidatePhysicalFileExists(path, isVault, nameof(request.LicensePath));
            if (err != null) return err;
        }

        return null;
    }

    private string? ValidatePhysicalFileExists(string relativePath, bool isVault, string fieldName)
    {
        try
        {
            var physicalPath = storageService.GetFilePhysicalPath(relativePath, isVault);
            if (!System.IO.File.Exists(physicalPath))
            {
                return $"{fieldName} does not exist on the server. Please upload the file first.";
            }

            return null;
        }
        catch (ArgumentException)
        {
            return $"{fieldName} is not a valid storage path.";
        }
    }

    private CompanyEntityDto ToDto(CompanyEntity entity, bool canManage) => new()
    {
        Id = entity.Id,
        CompanyName = entity.CompanyName,
        CompanyNameEnglish = entity.CompanyNameEnglish,
        EntityCode = entity.EntityCode,
        CINumber = canManage ? entity.CINumber : null,
        RegisteredAddress = entity.RegisteredAddress,
        OfficeAddress = entity.OfficeAddress,
        ZipCode = entity.ZipCode,
        LegalRepresentative = entity.LegalRepresentative,
        LegalRepresentativeLegalName = canManage ? entity.LegalRepresentativeLegalName : null,
        CompanyType = canManage ? entity.CompanyType : null,
        EstablishmentDate = canManage ? entity.EstablishmentDate : null,
        ExpiryDate = canManage ? entity.ExpiryDate : null,
        BankName = entity.BankName,
        BankAccount = entity.BankAccount,
        BankAccountName = entity.BankAccountName,
        SwiftCode = entity.SwiftCode,
        BankCode = entity.BankCode,
        BankAddress = entity.BankAddress,
        LogoPath = entity.LogoPath,
        LogoUrl = string.IsNullOrWhiteSpace(entity.LogoPath) ? null : storageService.RelativePathToInternetUrl(entity.LogoPath, isVault: false),
        SealPath = entity.SealPath,
        SealUrl = string.IsNullOrWhiteSpace(entity.SealPath) ? null : storageService.RelativePathToInternetUrl(entity.SealPath, isVault: false),
        LicensePath = entity.LicensePath,
        LicenseUrl = string.IsNullOrWhiteSpace(entity.LicensePath)
            ? null
            : storageService.RelativePathToInternetUrl(entity.LicensePath, isVault: entity.LicensePath.StartsWith("company-certs", StringComparison.Ordinal)),
        OrganizationCertificatePath = canManage ? entity.OrganizationCertificatePath : null,
        OrganizationCertificateUrl = canManage && !string.IsNullOrWhiteSpace(entity.OrganizationCertificatePath)
            ? storageService.RelativePathToInternetUrl(entity.OrganizationCertificatePath, isVault: true)
            : null,
        RegisteredCapital = canManage ? entity.RegisteredCapital : null,
        OperationStatus = canManage ? entity.OperationStatus : null,
        SCRLocation = canManage ? entity.SCRLocation : null,
        CompanySecretary = canManage ? entity.CompanySecretary : null,
        BaseCurrency = canManage ? entity.BaseCurrency : null,
        CreateLedger = entity.CreateLedger,
        LockedBeforeDate = canManage ? entity.LockedBeforeDate : null,
        CreationTime = entity.CreationTime,
        UpdateTime = entity.UpdateTime
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
