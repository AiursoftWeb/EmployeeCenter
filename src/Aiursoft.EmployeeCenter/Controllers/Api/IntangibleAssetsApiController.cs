using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/intangible-assets")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class IntangibleAssetsApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager,
    AssetFileService assetFiles) : ControllerBase
{
    [HttpGet("mine")]
    public async Task<IActionResult> ListMine()
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var publicAssets = await context.IntangibleAssets
            .AsNoTracking()
            .Include(a => a.Assignee)
            .Include(a => a.CompanyEntity)
            .Where(a => a.IsPublic)
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();

        var myAssets = await context.IntangibleAssets
            .AsNoTracking()
            .Include(a => a.Assignee)
            .Include(a => a.CompanyEntity)
            .Where(a => a.AssigneeId == userId)
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();

        return this.Protocol(new MyIntangibleAssetsResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved visible intangible assets.",
            PublicAssets = publicAssets.Select(a => MapDto(a, includePassword: false)).ToList(),
            AssignedToMe = myAssets.Select(a => MapDto(a, includePassword: false)).ToList()
        });
    }

    [HttpGet("mine/{id:guid}")]
    public async Task<IActionResult> GetMine(Guid id)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var asset = await context.IntangibleAssets
            .AsNoTracking()
            .Include(a => a.Assignee)
            .Include(a => a.CompanyEntity)
            .FirstOrDefaultAsync(a => a.Id == id && (a.IsPublic || a.AssigneeId == userId));

        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Intangible asset not found or not accessible." });
        }

        return this.Protocol(new IntangibleAssetDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved intangible asset details.",
            Asset = MapDto(asset, includePassword: false)
        });
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> List(
        [FromQuery] int? companyEntityId = null,
        [FromQuery] string? type = null,
        [FromQuery] string? status = null,
        [FromQuery] string? assigneeId = null,
        [FromQuery] string? search = null)
    {
        var query = context.IntangibleAssets
            .AsNoTracking()
            .Include(a => a.Assignee)
            .Include(a => a.CompanyEntity)
            .AsQueryable();

        if (companyEntityId.HasValue)
        {
            query = query.Where(a => a.CompanyEntityId == companyEntityId.Value);
        }

        if (!string.IsNullOrWhiteSpace(type))
        {
            if (!Enum.TryParse<IntangibleAssetType>(type.Trim(), ignoreCase: true, out var parsedType))
            {
                return this.InvalidInput($"Invalid intangible asset type '{type}'. Allowed: {string.Join(", ", Enum.GetNames<IntangibleAssetType>())}.");
            }

            query = query.Where(a => a.Type == parsedType);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<IntangibleAssetStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
            {
                return this.InvalidInput($"Invalid intangible asset status '{status}'. Allowed: {string.Join(", ", Enum.GetNames<IntangibleAssetStatus>())}.");
            }

            query = query.Where(a => a.Status == parsedStatus);
        }

        if (!string.IsNullOrWhiteSpace(assigneeId))
        {
            query = query.Where(a => a.AssigneeId == assigneeId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(a =>
                a.Name.Contains(term) ||
                (a.Supplier != null && a.Supplier.Contains(term)) ||
                (a.FilingNumber != null && a.FilingNumber.Contains(term)));
        }

        var assets = await query
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();

        return this.Protocol(new IntangibleAssetListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved intangible assets.",
            Assets = assets.Select(a => MapDto(a, includePassword: false)).ToList()
        });
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Get(Guid id, [FromQuery] bool includePassword = false)
    {
        var asset = await LoadWithDetailsAsync(id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Intangible asset not found." });
        }

        return this.Protocol(new IntangibleAssetDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved intangible asset details.",
            Asset = MapDto(asset, includePassword)
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Create([FromBody] CreateIntangibleAssetRequest request)
    {
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return this.InvalidInput("Name is required.");
        }

        if (!Enum.TryParse<IntangibleAssetType>(request.Type.Trim(), ignoreCase: true, out var type))
        {
            return this.InvalidInput($"Invalid type '{request.Type}'. Allowed: {string.Join(", ", Enum.GetNames<IntangibleAssetType>())}.");
        }

        if (!Enum.TryParse<IntangibleAssetStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            return this.InvalidInput($"Invalid status '{request.Status}'. Allowed: {string.Join(", ", Enum.GetNames<IntangibleAssetStatus>())}.");
        }

        var managementUrl = TrimOrNull(request.ManagementUrl);
        if (managementUrl != null && !Uri.TryCreate(managementUrl, UriKind.Absolute, out _))
        {
            return this.InvalidInput("ManagementUrl must be a valid absolute URL.");
        }

        var refError = await ValidateReferencesAsync(request.CompanyEntityId, request.AssigneeId);
        if (refError != null)
        {
            return this.InvalidInput(refError);
        }

        var trademarkUrl = TrimOrNull(request.TrademarkImageUrl);
        var invoiceUrl = TrimOrNull(request.InvoiceFileUrl);
        var certUrl = TrimOrNull(request.RegistrationCertificateUrl);

        if (trademarkUrl != null && !assetFiles.IsExistingFile(trademarkUrl, AssetFileService.TrademarkImageFolder, isVault: false))
        {
            return this.InvalidInput("TrademarkImageUrl must reference an uploaded file in 'intangible-assets/trademark-images/'.");
        }

        if (invoiceUrl != null && !assetFiles.IsExistingFile(invoiceUrl, AssetFileService.IntangibleAssetInvoiceFolder, isVault: true))
        {
            return this.InvalidInput("InvoiceFileUrl must reference an uploaded file in 'intangible-asset-invoices/'.");
        }

        if (certUrl != null && !assetFiles.IsExistingFile(certUrl, AssetFileService.IntangibleAssetCertificateFolder, isVault: true))
        {
            return this.InvalidInput("RegistrationCertificateUrl must reference an uploaded file in 'intangible-asset-certificates/'.");
        }

        var now = DateTime.UtcNow;
        var asset = new IntangibleAsset
        {
            Name = name,
            Type = type,
            Status = status,
            Supplier = TrimOrNull(request.Supplier),
            Account = TrimOrNull(request.Account),
            Password = request.Password,
            ManagementUrl = managementUrl,
            FilingNumber = TrimOrNull(request.FilingNumber),
            FilingSubject = TrimOrNull(request.FilingSubject),
            FilingQueryMethod = TrimOrNull(request.FilingQueryMethod),
            RegistrationDate = request.RegistrationDate,
            ExpirationDate = request.ExpirationDate,
            PurchasePrice = request.PurchasePrice,
            Currency = string.IsNullOrWhiteSpace(request.Currency) ? "CNY" : request.Currency.Trim().ToUpperInvariant(),
            TrademarkImageUrl = trademarkUrl,
            InvoiceFileUrl = invoiceUrl,
            RegistrationCertificateUrl = certUrl,
            IsPublic = request.IsPublic,
            CompanyEntityId = request.CompanyEntityId,
            AssigneeId = TrimOrNull(request.AssigneeId),
            Description = TrimOrNull(request.Description),
            CreatedAt = now,
            UpdatedAt = now
        };

        context.IntangibleAssets.Add(asset);
        await context.SaveChangesAsync();

        var reloaded = await LoadWithDetailsAsync(asset.Id);
        return this.Protocol(new IntangibleAssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Intangible asset created.",
            Asset = MapDto(reloaded!, includePassword: false)
        });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateIntangibleAssetRequest request)
    {
        var asset = await context.IntangibleAssets.FirstOrDefaultAsync(a => a.Id == id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Intangible asset not found." });
        }

        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return this.InvalidInput("Name is required.");
        }

        if (!Enum.TryParse<IntangibleAssetType>(request.Type.Trim(), ignoreCase: true, out var type))
        {
            return this.InvalidInput($"Invalid type '{request.Type}'. Allowed: {string.Join(", ", Enum.GetNames<IntangibleAssetType>())}.");
        }

        if (!Enum.TryParse<IntangibleAssetStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            return this.InvalidInput($"Invalid status '{request.Status}'. Allowed: {string.Join(", ", Enum.GetNames<IntangibleAssetStatus>())}.");
        }

        var managementUrl = TrimOrNull(request.ManagementUrl);
        if (managementUrl != null && !Uri.TryCreate(managementUrl, UriKind.Absolute, out _))
        {
            return this.InvalidInput("ManagementUrl must be a valid absolute URL.");
        }

        var refError = await ValidateReferencesAsync(request.CompanyEntityId, request.AssigneeId);
        if (refError != null)
        {
            return this.InvalidInput(refError);
        }

        var trademarkUrl = TrimOrNull(request.TrademarkImageUrl);
        var invoiceUrl = TrimOrNull(request.InvoiceFileUrl);
        var certUrl = TrimOrNull(request.RegistrationCertificateUrl);

        if (!assetFiles.IsValidReplacement(trademarkUrl, asset.TrademarkImageUrl, AssetFileService.TrademarkImageFolder, isVault: false))
        {
            return this.InvalidInput("TrademarkImageUrl must keep the existing value, be cleared, or reference an uploaded file in 'intangible-assets/trademark-images/'.");
        }

        if (!assetFiles.IsValidReplacement(invoiceUrl, asset.InvoiceFileUrl, AssetFileService.IntangibleAssetInvoiceFolder, isVault: true))
        {
            return this.InvalidInput("InvoiceFileUrl must keep the existing value, be cleared, or reference an uploaded file in 'intangible-asset-invoices/'.");
        }

        if (!assetFiles.IsValidReplacement(certUrl, asset.RegistrationCertificateUrl, AssetFileService.IntangibleAssetCertificateFolder, isVault: true))
        {
            return this.InvalidInput("RegistrationCertificateUrl must keep the existing value, be cleared, or reference an uploaded file in 'intangible-asset-certificates/'.");
        }

        asset.Name = name;
        asset.Type = type;
        asset.Status = status;
        asset.Supplier = TrimOrNull(request.Supplier);
        asset.Account = TrimOrNull(request.Account);
        if (!request.KeepExistingPassword)
        {
            asset.Password = request.Password;
        }

        asset.ManagementUrl = managementUrl;
        asset.FilingNumber = TrimOrNull(request.FilingNumber);
        asset.FilingSubject = TrimOrNull(request.FilingSubject);
        asset.FilingQueryMethod = TrimOrNull(request.FilingQueryMethod);
        asset.RegistrationDate = request.RegistrationDate;
        asset.ExpirationDate = request.ExpirationDate;
        asset.PurchasePrice = request.PurchasePrice;
        asset.Currency = string.IsNullOrWhiteSpace(request.Currency) ? "CNY" : request.Currency.Trim().ToUpperInvariant();
        asset.TrademarkImageUrl = trademarkUrl;
        asset.InvoiceFileUrl = invoiceUrl;
        asset.RegistrationCertificateUrl = certUrl;
        asset.IsPublic = request.IsPublic;
        asset.CompanyEntityId = request.CompanyEntityId;
        asset.AssigneeId = TrimOrNull(request.AssigneeId);
        asset.Description = TrimOrNull(request.Description);
        asset.UpdatedAt = DateTime.UtcNow;

        await context.SaveChangesAsync();

        var reloaded = await LoadWithDetailsAsync(asset.Id);
        return this.Protocol(new IntangibleAssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Intangible asset updated.",
            Asset = MapDto(reloaded!, includePassword: false)
        });
    }

    [HttpPost("{id:guid}/assign")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignIntangibleAssetRequest request)
    {
        var asset = await context.IntangibleAssets.FirstOrDefaultAsync(a => a.Id == id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Intangible asset not found." });
        }

        var assigneeId = request.AssigneeId.Trim();
        if (!await context.Users.AnyAsync(u => u.Id == assigneeId))
        {
            return this.InvalidInput($"Assignee '{assigneeId}' does not exist.");
        }

        asset.AssigneeId = assigneeId;
        asset.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();

        var reloaded = await LoadWithDetailsAsync(asset.Id);
        return this.Protocol(new IntangibleAssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Intangible asset assigned.",
            Asset = MapDto(reloaded!, includePassword: false)
        });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Delete(Guid id)
    {
        var asset = await context.IntangibleAssets.FirstOrDefaultAsync(a => a.Id == id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Intangible asset not found." });
        }

        context.IntangibleAssets.Remove(asset);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "Intangible asset deleted."
        });
    }

    private async Task<string?> ValidateReferencesAsync(int? companyEntityId, string? assigneeId)
    {
        if (companyEntityId.HasValue && !await context.CompanyEntities.AnyAsync(c => c.Id == companyEntityId.Value))
        {
            return $"Company entity '{companyEntityId.Value}' does not exist.";
        }

        if (!string.IsNullOrWhiteSpace(assigneeId) && !await context.Users.AnyAsync(u => u.Id == assigneeId.Trim()))
        {
            return $"Assignee '{assigneeId}' does not exist.";
        }

        return null;
    }

    private Task<IntangibleAsset?> LoadWithDetailsAsync(Guid id) =>
        context.IntangibleAssets
            .AsNoTracking()
            .Include(a => a.Assignee)
            .Include(a => a.CompanyEntity)
            .FirstOrDefaultAsync(a => a.Id == id);

    private IntangibleAssetDto MapDto(IntangibleAsset asset, bool includePassword) => new()
    {
        Id = asset.Id,
        Name = asset.Name,
        Type = asset.Type.ToString(),
        Status = asset.Status.ToString(),
        Supplier = asset.Supplier,
        Account = asset.Account,
        HasPassword = !string.IsNullOrEmpty(asset.Password),
        Password = includePassword ? asset.Password : null,
        ManagementUrl = asset.ManagementUrl,
        FilingNumber = asset.FilingNumber,
        FilingSubject = asset.FilingSubject,
        FilingQueryMethod = asset.FilingQueryMethod,
        RegistrationDate = asset.RegistrationDate,
        ExpirationDate = asset.ExpirationDate,
        PurchasePrice = asset.PurchasePrice,
        Currency = asset.Currency,
        TrademarkImageUrl = asset.TrademarkImageUrl,
        TrademarkImageDownloadUrl = string.IsNullOrWhiteSpace(asset.TrademarkImageUrl) ? null : assetFiles.GetInternetUrl(asset.TrademarkImageUrl),
        InvoiceFileUrl = asset.InvoiceFileUrl,
        InvoiceDownloadUrl = string.IsNullOrWhiteSpace(asset.InvoiceFileUrl) ? null : assetFiles.GetInternetUrl(asset.InvoiceFileUrl),
        RegistrationCertificateUrl = asset.RegistrationCertificateUrl,
        RegistrationCertificateDownloadUrl = string.IsNullOrWhiteSpace(asset.RegistrationCertificateUrl) ? null : assetFiles.GetInternetUrl(asset.RegistrationCertificateUrl),
        IsPublic = asset.IsPublic,
        CompanyEntityId = asset.CompanyEntityId,
        CompanyEntityName = asset.CompanyEntity?.CompanyName,
        AssigneeId = asset.AssigneeId,
        AssigneeDisplayName = asset.Assignee?.DisplayName,
        Description = asset.Description,
        CreatedAt = asset.CreatedAt,
        UpdatedAt = asset.UpdatedAt
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
