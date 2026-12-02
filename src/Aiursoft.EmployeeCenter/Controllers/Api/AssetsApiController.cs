using System.Globalization;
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

[Route("api/v1/assets")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AssetsApiController(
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

        var assets = await context.Assets
            .AsNoTracking()
            .Include(a => a.Model)
                .ThenInclude(m => m.Category)
            .Include(a => a.Location)
            .Include(a => a.Vendor)
            .Include(a => a.Assignee)
            .Where(a => a.AssigneeId == userId)
            .OrderByDescending(a => a.UpdatedAt)
            .ToListAsync();

        return this.Protocol(new AssetListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved your assigned assets.",
            Assets = assets.Select(a => MapAsset(a, includeSensitiveFinance: false)).ToList()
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

        var asset = await context.Assets
            .AsNoTracking()
            .Include(a => a.Model)
                .ThenInclude(m => m.Category)
            .Include(a => a.Location)
            .Include(a => a.Vendor)
            .Include(a => a.Assignee)
            .Include(a => a.Histories)
                .ThenInclude(h => h.Operator)
            .FirstOrDefaultAsync(a => a.Id == id && a.AssigneeId == userId);

        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset not found or not assigned to you." });
        }

        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved asset details.",
            Asset = MapAsset(asset, includeSensitiveFinance: false),
            Histories = asset.Histories
                .OrderByDescending(h => h.Timestamp)
                .Select(MapHistory)
                .ToList()
        });
    }

    [HttpPost("mine/{id:guid}/confirm")]
    public async Task<IActionResult> ConfirmMine(Guid id)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var asset = await context.Assets
            .FirstOrDefaultAsync(a => a.Id == id && a.AssigneeId == userId);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset not found or not assigned to you." });
        }

        if (asset.Status != AssetStatus.PendingAccept)
        {
            return this.InvalidInput($"Asset status is '{asset.Status}'; only PendingAccept assets can be confirmed.");
        }

        asset.Status = AssetStatus.InUse;
        asset.UpdatedAt = DateTime.UtcNow;

        context.AssetHistories.Add(new AssetHistory
        {
            AssetId = asset.Id,
            ActionType = "ACKNOWLEDGE",
            FieldName = nameof(Asset.Status),
            OldValue = AssetStatus.PendingAccept.ToString(),
            NewValue = AssetStatus.InUse.ToString(),
            OperatorId = userId,
            Reason = "User confirmed receipt.",
            Timestamp = DateTime.UtcNow
        });

        await context.SaveChangesAsync();

        var reloaded = await LoadAssetWithDetailsAsync(asset.Id);
        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Asset receipt confirmed.",
            Asset = MapAsset(reloaded!, includeSensitiveFinance: false),
            Histories = reloaded!.Histories.OrderByDescending(h => h.Timestamp).Select(MapHistory).ToList()
        });
    }

    [HttpPost("mine/{id:guid}/reject")]
    public async Task<IActionResult> RejectMine(Guid id, [FromBody] RejectAssetRequest request)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return this.InvalidInput("Rejection reason is required.");
        }

        var asset = await context.Assets
            .FirstOrDefaultAsync(a => a.Id == id && a.AssigneeId == userId);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset not found or not assigned to you." });
        }

        if (asset.Status != AssetStatus.PendingAccept)
        {
            return this.InvalidInput($"Asset status is '{asset.Status}'; only PendingAccept assets can be rejected.");
        }

        asset.Status = AssetStatus.Idle;
        asset.AssigneeId = null;
        asset.UpdatedAt = DateTime.UtcNow;

        context.AssetHistories.Add(new AssetHistory
        {
            AssetId = asset.Id,
            ActionType = "REJECT",
            FieldName = nameof(Asset.Status),
            OldValue = AssetStatus.PendingAccept.ToString(),
            NewValue = AssetStatus.Idle.ToString(),
            OperatorId = userId,
            Reason = $"User rejected receipt. Reason: {request.Reason.Trim()}",
            Timestamp = DateTime.UtcNow
        });

        await context.SaveChangesAsync();

        var reloaded = await LoadAssetWithDetailsAsync(asset.Id);
        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Asset receipt rejected.",
            Asset = MapAsset(reloaded!, includeSensitiveFinance: false),
            Histories = reloaded!.Histories.OrderByDescending(h => h.Timestamp).Select(MapHistory).ToList()
        });
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> List(
        [FromQuery] int? companyEntityId = null,
        [FromQuery] string? status = null,
        [FromQuery] string? assigneeId = null,
        [FromQuery] int? locationId = null,
        [FromQuery] string? search = null)
    {
        var query = context.Assets
            .AsNoTracking()
            .Include(a => a.Model)
                .ThenInclude(m => m.Category)
            .Include(a => a.Assignee)
            .Include(a => a.Location)
            .Include(a => a.CompanyEntity)
            .Include(a => a.Vendor)
            .AsQueryable();

        if (companyEntityId.HasValue)
        {
            query = query.Where(a => a.CompanyEntityId == companyEntityId.Value);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<AssetStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
            {
                return this.InvalidInput($"Invalid asset status '{status}'. Allowed: {string.Join(", ", Enum.GetNames<AssetStatus>())}.");
            }

            query = query.Where(a => a.Status == parsedStatus);
        }

        if (!string.IsNullOrWhiteSpace(assigneeId))
        {
            query = query.Where(a => a.AssigneeId == assigneeId.Trim());
        }

        if (locationId.HasValue)
        {
            query = query.Where(a => a.LocationId == locationId.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(a =>
                a.AssetTag.Contains(term) ||
                (a.SerialNumber != null && a.SerialNumber.Contains(term)) ||
                a.Model.Brand.Contains(term) ||
                a.Model.ModelName.Contains(term));
        }

        var assets = await query
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();

        return this.Protocol(new AssetListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved assets.",
            Assets = assets.Select(a => MapAsset(a, includeSensitiveFinance: true)).ToList()
        });
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Get(Guid id)
    {
        var asset = await LoadAssetWithDetailsAsync(id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset not found." });
        }

        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved asset details.",
            Asset = MapAsset(asset, includeSensitiveFinance: true),
            Histories = asset.Histories.OrderByDescending(h => h.Timestamp).Select(MapHistory).ToList()
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Create([FromBody] CreateAssetRequest request)
    {
        var assetTag = request.AssetTag.Trim();
        if (string.IsNullOrWhiteSpace(assetTag))
        {
            return this.InvalidInput("AssetTag is required.");
        }

        if (!Enum.TryParse<AssetStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            return this.InvalidInput($"Invalid asset status '{request.Status}'. Allowed: {string.Join(", ", Enum.GetNames<AssetStatus>())}.");
        }

        if (await context.Assets.AnyAsync(a => a.AssetTag == assetTag))
        {
            return this.Protocol(new AiurResponse { Code = Code.Conflict, Message = $"Asset tag '{assetTag}' already exists." });
        }

        var validationError = await ValidateReferencesAsync(
            request.ModelId,
            request.AssigneeId,
            request.LocationId,
            request.CompanyEntityId,
            request.VendorId);
        if (validationError != null)
        {
            return this.InvalidInput(validationError);
        }

        var invoiceUrl = string.IsNullOrWhiteSpace(request.InvoiceFileUrl) ? null : request.InvoiceFileUrl.Trim();
        if (invoiceUrl != null && !assetFiles.IsExistingFile(invoiceUrl, AssetFileService.AssetInvoiceFolder, isVault: true))
        {
            return this.InvalidInput("InvoiceFileUrl must reference an uploaded file in 'asset-invoices/'.");
        }

        var operatorId = userManager.GetUserId(User)!;
        var now = DateTime.UtcNow;
        var asset = new Asset
        {
            AssetTag = assetTag,
            SerialNumber = string.IsNullOrWhiteSpace(request.SerialNumber) ? null : request.SerialNumber.Trim(),
            ModelId = request.ModelId,
            Status = status,
            AssigneeId = string.IsNullOrWhiteSpace(request.AssigneeId) ? null : request.AssigneeId.Trim(),
            LocationId = request.LocationId,
            CompanyEntityId = request.CompanyEntityId,
            PurchaseDate = request.PurchaseDate,
            PurchasePrice = request.PurchasePrice,
            VendorId = request.VendorId,
            WarrantyExpireDate = request.WarrantyExpireDate,
            InvoiceFileUrl = invoiceUrl,
            IsReimbursed = request.IsReimbursed,
            CreatedAt = now,
            UpdatedAt = now
        };

        context.Assets.Add(asset);
        context.AssetHistories.Add(new AssetHistory
        {
            AssetId = asset.Id,
            ActionType = "CREATE",
            OperatorId = operatorId,
            Reason = "Asset created.",
            Timestamp = now
        });

        if (!string.IsNullOrEmpty(asset.AssigneeId))
        {
            context.AssetHistories.Add(new AssetHistory
            {
                AssetId = asset.Id,
                ActionType = "ASSIGN",
                FieldName = nameof(Asset.AssigneeId),
                OldValue = null,
                NewValue = asset.AssigneeId,
                OperatorId = operatorId,
                Reason = "Assigned during creation.",
                Timestamp = now
            });
        }

        await context.SaveChangesAsync();

        var reloaded = await LoadAssetWithDetailsAsync(asset.Id);
        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Asset created.",
            Asset = MapAsset(reloaded!, includeSensitiveFinance: true),
            Histories = reloaded!.Histories.OrderByDescending(h => h.Timestamp).Select(MapHistory).ToList()
        });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateAssetRequest request)
    {
        var asset = await context.Assets.FirstOrDefaultAsync(a => a.Id == id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset not found." });
        }

        var assetTag = request.AssetTag.Trim();
        if (string.IsNullOrWhiteSpace(assetTag))
        {
            return this.InvalidInput("AssetTag is required.");
        }

        if (!Enum.TryParse<AssetStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            return this.InvalidInput($"Invalid asset status '{request.Status}'. Allowed: {string.Join(", ", Enum.GetNames<AssetStatus>())}.");
        }

        if (await context.Assets.AnyAsync(a => a.AssetTag == assetTag && a.Id != id))
        {
            return this.Protocol(new AiurResponse { Code = Code.Conflict, Message = $"Asset tag '{assetTag}' already exists." });
        }

        var validationError = await ValidateReferencesAsync(
            request.ModelId,
            request.AssigneeId,
            request.LocationId,
            request.CompanyEntityId,
            request.VendorId);
        if (validationError != null)
        {
            return this.InvalidInput(validationError);
        }

        var invoiceUrl = string.IsNullOrWhiteSpace(request.InvoiceFileUrl) ? null : request.InvoiceFileUrl.Trim();
        if (!assetFiles.IsValidReplacement(invoiceUrl, asset.InvoiceFileUrl, AssetFileService.AssetInvoiceFolder, isVault: true))
        {
            return this.InvalidInput("InvoiceFileUrl must keep the existing value, be cleared, or reference an uploaded file in 'asset-invoices/'.");
        }

        var operatorId = userManager.GetUserId(User)!;
        var now = DateTime.UtcNow;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Asset updated." : request.Reason.Trim();
        var newSerial = string.IsNullOrWhiteSpace(request.SerialNumber) ? null : request.SerialNumber.Trim();
        var newAssigneeId = string.IsNullOrWhiteSpace(request.AssigneeId) ? null : request.AssigneeId.Trim();

        void LogChange(string fieldName, string? oldValue, string? newValue)
        {
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                context.AssetHistories.Add(new AssetHistory
                {
                    AssetId = asset.Id,
                    ActionType = "UPDATE",
                    FieldName = fieldName,
                    OldValue = oldValue,
                    NewValue = newValue,
                    OperatorId = operatorId,
                    Reason = reason,
                    Timestamp = now
                });
            }
        }

        LogChange(nameof(Asset.AssetTag), asset.AssetTag, assetTag);
        LogChange(nameof(Asset.SerialNumber), asset.SerialNumber, newSerial);
        LogChange(nameof(Asset.ModelId), asset.ModelId.ToString(CultureInfo.InvariantCulture), request.ModelId.ToString(CultureInfo.InvariantCulture));
        LogChange(nameof(Asset.Status), asset.Status.ToString(), status.ToString());
        LogChange(nameof(Asset.AssigneeId), asset.AssigneeId, newAssigneeId);
        LogChange(nameof(Asset.LocationId), asset.LocationId?.ToString(CultureInfo.InvariantCulture), request.LocationId?.ToString(CultureInfo.InvariantCulture));
        LogChange(nameof(Asset.CompanyEntityId), asset.CompanyEntityId?.ToString(CultureInfo.InvariantCulture), request.CompanyEntityId?.ToString(CultureInfo.InvariantCulture));
        LogChange(nameof(Asset.PurchaseDate), asset.PurchaseDate?.ToString("O", CultureInfo.InvariantCulture), request.PurchaseDate?.ToString("O", CultureInfo.InvariantCulture));
        LogChange(nameof(Asset.PurchasePrice), asset.PurchasePrice?.ToString(CultureInfo.InvariantCulture), request.PurchasePrice?.ToString(CultureInfo.InvariantCulture));
        LogChange(nameof(Asset.VendorId), asset.VendorId?.ToString(CultureInfo.InvariantCulture), request.VendorId?.ToString(CultureInfo.InvariantCulture));
        LogChange(nameof(Asset.WarrantyExpireDate), asset.WarrantyExpireDate?.ToString("O", CultureInfo.InvariantCulture), request.WarrantyExpireDate?.ToString("O", CultureInfo.InvariantCulture));
        LogChange(nameof(Asset.InvoiceFileUrl), asset.InvoiceFileUrl, invoiceUrl);
        LogChange(nameof(Asset.IsReimbursed), asset.IsReimbursed.ToString(), request.IsReimbursed.ToString());

        asset.AssetTag = assetTag;
        asset.SerialNumber = newSerial;
        asset.ModelId = request.ModelId;
        asset.Status = status;
        asset.AssigneeId = newAssigneeId;
        asset.LocationId = request.LocationId;
        asset.CompanyEntityId = request.CompanyEntityId;
        asset.PurchaseDate = request.PurchaseDate;
        asset.PurchasePrice = request.PurchasePrice;
        asset.VendorId = request.VendorId;
        asset.WarrantyExpireDate = request.WarrantyExpireDate;
        asset.InvoiceFileUrl = invoiceUrl;
        asset.IsReimbursed = request.IsReimbursed;
        asset.UpdatedAt = now;

        await context.SaveChangesAsync();

        var reloaded = await LoadAssetWithDetailsAsync(asset.Id);
        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Asset updated.",
            Asset = MapAsset(reloaded!, includeSensitiveFinance: true),
            Histories = reloaded!.Histories.OrderByDescending(h => h.Timestamp).Select(MapHistory).ToList()
        });
    }

    [HttpPost("{id:guid}/assign")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignAssetRequest request)
    {
        var asset = await context.Assets.FirstOrDefaultAsync(a => a.Id == id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset not found." });
        }

        if (asset.Status != AssetStatus.Idle)
        {
            return this.InvalidInput($"Only Idle assets can be assigned (current status: {asset.Status}).");
        }

        var assigneeId = request.AssigneeId.Trim();
        var assignee = await context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == assigneeId);
        if (assignee == null)
        {
            return this.InvalidInput($"Assignee '{assigneeId}' does not exist.");
        }

        var operatorId = userManager.GetUserId(User)!;
        var now = DateTime.UtcNow;
        asset.Status = AssetStatus.PendingAccept;
        asset.AssigneeId = assignee.Id;
        asset.UpdatedAt = now;

        context.AssetHistories.Add(new AssetHistory
        {
            AssetId = asset.Id,
            ActionType = "ASSIGN",
            FieldName = nameof(Asset.AssigneeId),
            OldValue = null,
            NewValue = assignee.Id,
            OperatorId = operatorId,
            Reason = string.IsNullOrWhiteSpace(request.Notes)
                ? $"Assigned to user {assignee.Id}."
                : $"Assigned to user {assignee.Id}. Notes: {request.Notes.Trim()}",
            Timestamp = now
        });

        await context.SaveChangesAsync();

        var reloaded = await LoadAssetWithDetailsAsync(asset.Id);
        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Asset assigned and pending acceptance.",
            Asset = MapAsset(reloaded!, includeSensitiveFinance: true),
            Histories = reloaded!.Histories.OrderByDescending(h => h.Timestamp).Select(MapHistory).ToList()
        });
    }

    [HttpPost("{id:guid}/return")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> Return(Guid id, [FromBody] ReturnAssetRequest? request)
    {
        var asset = await context.Assets.FirstOrDefaultAsync(a => a.Id == id);
        if (asset == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset not found." });
        }

        if (asset.Status != AssetStatus.InUse && asset.Status != AssetStatus.PendingAccept)
        {
            return this.InvalidInput($"Only InUse or PendingAccept assets can be returned (current status: {asset.Status}).");
        }

        if (request?.LocationId != null && !await context.Locations.AnyAsync(l => l.Id == request.LocationId.Value))
        {
            return this.InvalidInput($"Location '{request.LocationId.Value}' does not exist.");
        }

        var operatorId = userManager.GetUserId(User)!;
        var now = DateTime.UtcNow;
        var oldStatus = asset.Status;

        asset.Status = AssetStatus.Idle;
        asset.AssigneeId = null;
        if (request?.LocationId != null)
        {
            asset.LocationId = request.LocationId.Value;
        }

        asset.UpdatedAt = now;

        context.AssetHistories.Add(new AssetHistory
        {
            AssetId = asset.Id,
            ActionType = "RETURN",
            FieldName = nameof(Asset.Status),
            OldValue = oldStatus.ToString(),
            NewValue = AssetStatus.Idle.ToString(),
            OperatorId = operatorId,
            Reason = string.IsNullOrWhiteSpace(request?.Reason) ? "Asset returned." : request.Reason.Trim(),
            Timestamp = now
        });

        await context.SaveChangesAsync();

        var reloaded = await LoadAssetWithDetailsAsync(asset.Id);
        return this.Protocol(new AssetDetailResponse
        {
            Code = Code.JobDone,
            Message = "Asset returned to Idle.",
            Asset = MapAsset(reloaded!, includeSensitiveFinance: true),
            Histories = reloaded!.Histories.OrderByDescending(h => h.Timestamp).Select(MapHistory).ToList()
        });
    }

    [HttpGet("categories")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> ListCategories()
    {
        var categories = await context.AssetCategories
            .AsNoTracking()
            .Include(c => c.Models)
            .OrderBy(c => c.Name)
            .ToListAsync();

        return this.Protocol(new AssetCategoryListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved asset categories.",
            Categories = categories.Select(c => new AssetCategoryDto
            {
                Id = c.Id,
                Name = c.Name,
                Code = c.Code,
                ModelCount = c.Models.Count
            }).ToList()
        });
    }

    [HttpPost("categories")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> CreateCategory([FromBody] CreateAssetCategoryRequest request)
    {
        var name = request.Name.Trim();
        var code = request.Code.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(code))
        {
            return this.InvalidInput("Category name and code are required.");
        }

        var category = new AssetCategory
        {
            Name = name,
            Code = code
        };
        context.AssetCategories.Add(category);
        await context.SaveChangesAsync();

        return this.Protocol(new AssetCategoryResponse
        {
            Code = Code.JobDone,
            Message = "Asset category created.",
            Category = new AssetCategoryDto
            {
                Id = category.Id,
                Name = category.Name,
                Code = category.Code,
                ModelCount = 0
            }
        });
    }

    [HttpDelete("categories/{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> DeleteCategory(int id)
    {
        var category = await context.AssetCategories
            .Include(c => c.Models)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (category == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Asset category not found." });
        }

        if (category.Models.Count != 0)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Cannot delete category '{category.Name}' because {category.Models.Count} asset model(s) reference it."
            });
        }

        context.AssetCategories.Remove(category);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "Asset category deleted."
        });
    }

    [HttpGet("models")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> ListModels()
    {
        var models = await context.AssetModels
            .AsNoTracking()
            .Include(m => m.Category)
            .OrderBy(m => m.Brand)
            .ThenBy(m => m.ModelName)
            .ToListAsync();

        return this.Protocol(new AssetModelListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved asset models.",
            Models = models.Select(m => new AssetModelDto
            {
                Id = m.Id,
                CategoryId = m.CategoryId,
                CategoryName = m.Category.Name,
                Brand = m.Brand,
                ModelName = m.ModelName,
                Specs = m.Specs
            }).ToList()
        });
    }

    [HttpPost("models")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> CreateModel([FromBody] CreateAssetModelRequest request)
    {
        var category = await context.AssetCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.CategoryId);
        if (category == null)
        {
            return this.InvalidInput($"Asset category '{request.CategoryId}' does not exist.");
        }

        var brand = request.Brand.Trim();
        var modelName = request.ModelName.Trim();
        if (string.IsNullOrWhiteSpace(brand) || string.IsNullOrWhiteSpace(modelName))
        {
            return this.InvalidInput("Brand and ModelName are required.");
        }

        var model = new AssetModel
        {
            CategoryId = category.Id,
            Brand = brand,
            ModelName = modelName,
            Specs = string.IsNullOrWhiteSpace(request.Specs) ? null : request.Specs.Trim()
        };
        context.AssetModels.Add(model);
        await context.SaveChangesAsync();

        return this.Protocol(new AssetModelResponse
        {
            Code = Code.JobDone,
            Message = "Asset model created.",
            Model = new AssetModelDto
            {
                Id = model.Id,
                CategoryId = category.Id,
                CategoryName = category.Name,
                Brand = model.Brand,
                ModelName = model.ModelName,
                Specs = model.Specs
            }
        });
    }

    [HttpGet("locations")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> ListLocations()
    {
        var locations = await context.Locations
            .AsNoTracking()
            .OrderBy(l => l.Name)
            .ToListAsync();

        return this.Protocol(new LocationListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved locations.",
            Locations = locations.Select(l => new LocationDto
            {
                Id = l.Id,
                Name = l.Name
            }).ToList()
        });
    }

    [HttpPost("locations")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> CreateLocation([FromBody] CreateLocationRequest request)
    {
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return this.InvalidInput("Location name is required.");
        }

        var location = new Location { Name = name };
        context.Locations.Add(location);
        await context.SaveChangesAsync();

        return this.Protocol(new LocationResponse
        {
            Code = Code.JobDone,
            Message = "Location created.",
            Location = new LocationDto
            {
                Id = location.Id,
                Name = location.Name
            }
        });
    }

    [HttpGet("vendors")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> ListVendors()
    {
        var vendors = await context.Vendors
            .AsNoTracking()
            .OrderBy(v => v.Name)
            .ToListAsync();

        return this.Protocol(new VendorListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved vendors.",
            Vendors = vendors.Select(v => new VendorDto
            {
                Id = v.Id,
                Name = v.Name,
                ContactInfo = v.ContactInfo
            }).ToList()
        });
    }

    [HttpPost("vendors")]
    [Authorize(Policy = AppPermissionNames.CanManageAssets)]
    public async Task<IActionResult> CreateVendor([FromBody] CreateVendorRequest request)
    {
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return this.InvalidInput("Vendor name is required.");
        }

        var vendor = new Vendor
        {
            Name = name,
            ContactInfo = string.IsNullOrWhiteSpace(request.ContactInfo) ? null : request.ContactInfo.Trim()
        };
        context.Vendors.Add(vendor);
        await context.SaveChangesAsync();

        return this.Protocol(new VendorResponse
        {
            Code = Code.JobDone,
            Message = "Vendor created.",
            Vendor = new VendorDto
            {
                Id = vendor.Id,
                Name = vendor.Name,
                ContactInfo = vendor.ContactInfo
            }
        });
    }

    private async Task<string?> ValidateReferencesAsync(
        int modelId,
        string? assigneeId,
        int? locationId,
        int? companyEntityId,
        int? vendorId)
    {
        if (!await context.AssetModels.AnyAsync(m => m.Id == modelId))
        {
            return $"Asset model '{modelId}' does not exist.";
        }

        if (!string.IsNullOrWhiteSpace(assigneeId) && !await context.Users.AnyAsync(u => u.Id == assigneeId.Trim()))
        {
            return $"Assignee '{assigneeId}' does not exist.";
        }

        if (locationId.HasValue && !await context.Locations.AnyAsync(l => l.Id == locationId.Value))
        {
            return $"Location '{locationId.Value}' does not exist.";
        }

        if (companyEntityId.HasValue && !await context.CompanyEntities.AnyAsync(c => c.Id == companyEntityId.Value))
        {
            return $"Company entity '{companyEntityId.Value}' does not exist.";
        }

        if (vendorId.HasValue && !await context.Vendors.AnyAsync(v => v.Id == vendorId.Value))
        {
            return $"Vendor '{vendorId.Value}' does not exist.";
        }

        return null;
    }

    private Task<Asset?> LoadAssetWithDetailsAsync(Guid id) =>
        context.Assets
            .AsNoTracking()
            .Include(a => a.Model)
                .ThenInclude(m => m.Category)
            .Include(a => a.Assignee)
            .Include(a => a.Location)
            .Include(a => a.CompanyEntity)
            .Include(a => a.Vendor)
            .Include(a => a.Histories)
                .ThenInclude(h => h.Operator)
            .FirstOrDefaultAsync(a => a.Id == id);

    private AssetDto MapAsset(Asset asset, bool includeSensitiveFinance) => new()
    {
        Id = asset.Id,
        AssetTag = asset.AssetTag,
        SerialNumber = asset.SerialNumber,
        ModelId = asset.ModelId,
        ModelName = asset.Model.ModelName,
        Brand = asset.Model.Brand,
        CategoryName = asset.Model.Category.Name,
        Status = asset.Status.ToString(),
        AssigneeId = asset.AssigneeId,
        AssigneeDisplayName = asset.Assignee?.DisplayName,
        LocationId = asset.LocationId,
        LocationName = asset.Location?.Name,
        CompanyEntityId = includeSensitiveFinance ? asset.CompanyEntityId : null,
        CompanyEntityName = includeSensitiveFinance ? asset.CompanyEntity?.CompanyName : null,
        PurchaseDate = asset.PurchaseDate,
        PurchasePrice = includeSensitiveFinance ? asset.PurchasePrice : null,
        VendorId = asset.VendorId,
        VendorName = asset.Vendor?.Name,
        WarrantyExpireDate = asset.WarrantyExpireDate,
        InvoiceFileUrl = asset.InvoiceFileUrl,
        InvoiceDownloadUrl = string.IsNullOrWhiteSpace(asset.InvoiceFileUrl) ? null : assetFiles.GetInternetUrl(asset.InvoiceFileUrl),
        IsReimbursed = includeSensitiveFinance ? asset.IsReimbursed : null,
        CreatedAt = asset.CreatedAt,
        UpdatedAt = asset.UpdatedAt
    };

    private static AssetHistoryDto MapHistory(AssetHistory history) => new()
    {
        Id = history.Id,
        AssetId = history.AssetId,
        ActionType = history.ActionType,
        FieldName = history.FieldName,
        OldValue = history.OldValue,
        NewValue = history.NewValue,
        OperatorId = history.OperatorId,
        OperatorDisplayName = history.Operator.DisplayName,
        Reason = history.Reason,
        Timestamp = history.Timestamp
    };
}
