using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.AssetCandidateViewModels;
using Aiursoft.EmployeeCenter.Models.AssetsViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Assets;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanManageAssets)]
[LimitPerMin]
public class AssetsController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager,
    AssetFileService assetFiles,
    CurrencyService currencyService,
    AssetCandidateService assetCandidateService,
    DocumentSequenceService documentSequenceService,
    StorageService storageService)
    : Controller
{
    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Assets",
        CascadedLinksIcon = "monitor",
        CascadedLinksOrder = 4,
        LinkText = "Manage IT Assets",
        LinkOrder = 1)]
    public async Task<IActionResult> Index(int? companyEntityId)
    {
        var allCompanyEntities = await context.CompanyEntities
            .OrderBy(e => e.CompanyName)
            .ToListAsync();

        // Default to the company entity with the most assets
        if (companyEntityId == null)
        {
            companyEntityId = await context.Assets
                .Where(a => a.CompanyEntityId != null)
                .GroupBy(a => a.CompanyEntityId)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .FirstOrDefaultAsync();
        }

        var query = context.Assets
            .Include(a => a.Model)
            .ThenInclude(m => m.Category)
            .Include(a => a.Assignee)
            .Include(a => a.Location)
            .Include(a => a.CompanyEntity)
            .AsQueryable();

        if (companyEntityId.HasValue)
        {
            query = query.Where(a => a.CompanyEntityId == companyEntityId.Value);
        }

        var assets = await query
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();

        return this.StackView(new IndexViewModel
        {
            Assets = assets,
            SelectedCompanyEntityId = companyEntityId,
            PendingAssetCandidateCount = await context.AssetCandidates.CountAsync(candidate =>
                candidate.Status == AssetCandidateStatus.Pending ||
                (candidate.Status == AssetCandidateStatus.ConfirmedForRegistration &&
                 !context.Assets.Any(asset => asset.AssetCandidateId == candidate.Id))),
            AllCompanyEntities = allCompanyEntities
        });
    }

    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Assets",
        CascadedLinksIcon = "monitor",
        CascadedLinksOrder = 4,
        LinkText = "Asset Candidates",
        LinkOrder = 2)]
    public async Task<IActionResult> Candidates()
    {
        var candidates = await context.AssetCandidates
            .Where(candidate => candidate.Status != AssetCandidateStatus.Superseded)
            .OrderBy(candidate => candidate.Status == AssetCandidateStatus.Pending ? 0 : 1)
            .ThenByDescending(candidate => candidate.CreatedAt)
            .ToListAsync();
        return this.StackView(new AssetCandidatesViewModel
        {
            Candidates = candidates,
            PendingCount = candidates.Count(candidate => candidate.Status == AssetCandidateStatus.Pending),
            RegisteredAssetIds = await context.Assets.AsNoTracking()
                .Where(asset => asset.AssetCandidateId != null)
                .ToDictionaryAsync(asset => asset.AssetCandidateId!.Value, asset => asset.Id)
        });
    }

    [HttpGet]
    public IActionResult ResolveCandidate()
    {
        return RedirectToAction(nameof(Candidates));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResolveCandidate(ResolveAssetCandidateViewModel model)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Please enter a resolution reason and select a valid decision.";
            return RedirectToAction(nameof(Candidates));
        }
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Forbid();
        try
        {
            await assetCandidateService.ResolveAsync(model.Id, model.Resolution, model.Reason, user);
        }
        catch (KeyNotFoundException)
        {
            TempData["Error"] = "Asset candidate not found. Refresh the candidate list and try again.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["Error"] = exception.Message;
        }
        if (TempData["Error"] == null)
        {
            TempData["Success"] = "Asset candidate decision saved.";
        }
        return RedirectToAction(nameof(Candidates));
    }

    private async Task<AssetCandidate?> FindCandidateAsync(Guid id)
    {
        var candidate = await context.AssetCandidates.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
        if (candidate == null && context.Database.IsSqlite())
        {
            candidate = await context.AssetCandidates
                .FromSqlInterpolated($"SELECT * FROM AssetCandidates WHERE Id = {id.ToString()} COLLATE NOCASE")
                .AsNoTracking().SingleOrDefaultAsync();
        }
        return candidate;
    }

    private Task<List<AssetPurchaseInvoiceViewModel>> GetSourceInvoicesAsync(Guid purchaseOrderId) =>
        context.AttachmentLinks.AsNoTracking()
            .Where(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                link.OwnerId == purchaseOrderId.ToString() && link.Category == AttachmentCategory.Invoice &&
                link.RemovedAt == null && link.Attachment != null &&
                link.Attachment.DeletedAt == null && link.Attachment.StorageArea == AttachmentStorageArea.Vault &&
                link.Attachment.ScanStatus == AttachmentScanStatus.Clean)
            .OrderBy(link => link.Id)
            .Select(link => new AssetPurchaseInvoiceViewModel(link.AttachmentId, link.Attachment!.OriginalFileName))
            .ToListAsync();

    private async Task<List<AssetReceiptPhotoViewModel>> GetReceiptPhotosAsync(long purchaseOrderLineId)
    {
        var acceptances = await context.DeliveryAcceptanceLines.AsNoTracking()
            .Where(line => line.PurchaseOrderLineId == purchaseOrderLineId && line.ReceivedQuantity > 0 &&
                line.DeliveryAcceptance != null && line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved)
            .Select(line => new { line.DeliveryAcceptanceId, line.DeliveryAcceptance!.AcceptanceNo })
            .ToListAsync();
        var ownerIds = acceptances.SelectMany(acceptance => new[]
            { acceptance.DeliveryAcceptanceId.ToString(), acceptance.DeliveryAcceptanceId.ToString().ToUpperInvariant() })
            .Distinct().ToArray();
        var links = await context.AttachmentLinks.AsNoTracking()
            .Where(link => ownerIds.Contains(link.OwnerId.ToUpper()) &&
                link.OwnerType == AttachmentOwnerType.DeliveryAcceptance && link.Category == AttachmentCategory.Receipt &&
                link.RemovedAt == null && link.Attachment != null && link.Attachment.DeletedAt == null &&
                link.Attachment.StorageArea == AttachmentStorageArea.Vault)
            .OrderBy(link => link.Id)
            .Select(link => new { link.OwnerId, link.AttachmentId, link.Attachment!.OriginalFileName, link.Attachment.StoragePath })
            .ToListAsync();
        return links.Select(link =>
        {
            var acceptance = acceptances.Single(item => item.DeliveryAcceptanceId == Guid.Parse(link.OwnerId));
            var available = false;
            try { available = System.IO.File.Exists(storageService.GetFilePhysicalPath(link.StoragePath, isVault: true)); }
            catch (ArgumentException) { }
            return new AssetReceiptPhotoViewModel(acceptance.DeliveryAcceptanceId, acceptance.AcceptanceNo,
                link.AttachmentId, link.OriginalFileName, available);
        }).ToList();
    }

    public async Task<IActionResult> SourceInvoice(Guid id, Guid attachmentId)
    {
        var asset = await context.Assets.AsNoTracking().Include(item => item.AssetCandidate)
            .SingleOrDefaultAsync(item => item.Id == id);
        if (asset?.AssetCandidate == null) return NotFound();
        var attachment = await context.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
            .Where(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                link.OwnerId == asset.AssetCandidate.PurchaseOrderId.ToString() &&
                link.Category == AttachmentCategory.Invoice && link.AttachmentId == attachmentId &&
                link.RemovedAt == null)
            .Select(link => link.Attachment).SingleOrDefaultAsync();
        if (attachment == null || attachment.DeletedAt != null ||
            attachment.StorageArea != AttachmentStorageArea.Vault || attachment.ScanStatus != AttachmentScanStatus.Clean)
            return NotFound();
        string physicalPath;
        try { physicalPath = storageService.GetFilePhysicalPath(attachment.StoragePath, isVault: true); }
        catch (ArgumentException) { return NotFound(); }
        if (!System.IO.File.Exists(physicalPath)) return NotFound();
        return PhysicalFile(physicalPath, "application/octet-stream", attachment.OriginalFileName);
    }

    public async Task<IActionResult> CandidateReceiptPhoto(Guid id, Guid acceptanceId, Guid attachmentId)
    {
        var candidate = await FindCandidateAsync(id);
        if (candidate?.Status != AssetCandidateStatus.ConfirmedForRegistration) return NotFound();
        return await ServeReceiptPhotoAsync(candidate.PurchaseOrderLineId, acceptanceId, attachmentId);
    }

    public async Task<IActionResult> ReceiptPhoto(Guid id, Guid acceptanceId, Guid attachmentId)
    {
        var asset = await context.Assets.AsNoTracking().Include(item => item.AssetCandidate)
            .SingleOrDefaultAsync(item => item.Id == id);
        if (asset?.AssetCandidate == null) return NotFound();
        return await ServeReceiptPhotoAsync(asset.AssetCandidate.PurchaseOrderLineId, acceptanceId, attachmentId);
    }

    private async Task<IActionResult> ServeReceiptPhotoAsync(long purchaseOrderLineId, Guid acceptanceId, Guid attachmentId)
    {
        if (!await context.DeliveryAcceptanceLines.AsNoTracking()
                .AnyAsync(line => line.PurchaseOrderLineId == purchaseOrderLineId &&
                    line.ReceivedQuantity > 0 && line.DeliveryAcceptanceId == acceptanceId &&
                    line.DeliveryAcceptance != null && line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved))
            return NotFound();
        var attachment = await context.AttachmentLinks.AsNoTracking()
            .Where(link => link.OwnerType == AttachmentOwnerType.DeliveryAcceptance &&
                (link.OwnerId == acceptanceId.ToString() || link.OwnerId == acceptanceId.ToString().ToUpperInvariant()) &&
                link.Category == AttachmentCategory.Receipt &&
                link.AttachmentId == attachmentId && link.RemovedAt == null && link.Attachment != null &&
                link.Attachment.DeletedAt == null && link.Attachment.StorageArea == AttachmentStorageArea.Vault)
            .Select(link => link.Attachment).SingleOrDefaultAsync();
        if (attachment == null || !new[] { ".jpg", ".jpeg", ".png" }
                .Contains(Path.GetExtension(attachment.OriginalFileName).ToLowerInvariant())) return NotFound();
        string physicalPath;
        try { physicalPath = storageService.GetFilePhysicalPath(attachment.StoragePath, isVault: true); }
        catch (ArgumentException) { return NotFound(); }
        if (!System.IO.File.Exists(physicalPath)) return NotFound();
        return PhysicalFile(physicalPath, attachment.ContentType == "image/png" ? "image/png" : "image/jpeg");
    }

    public async Task<IActionResult> Create(Guid? assetCandidateId)
    {
        AssetCandidate? candidate = null;
        if (assetCandidateId.HasValue)
        {
            candidate = await FindCandidateAsync(assetCandidateId.Value);
            if (candidate == null || candidate.Status != AssetCandidateStatus.ConfirmedForRegistration || candidate.Currency != "CNY")
                return RedirectToAction(nameof(Candidates));
            if (await context.Assets.AnyAsync(asset => asset.AssetCandidateId == candidate.Id))
                return RedirectToAction(nameof(Candidates));
        }
        return this.StackView(new CreateAssetViewModel
        {
            AssetCandidateId = candidate?.Id,
            Candidate = candidate,
            BuyerCompanyName = candidate?.BuyerCompanyName,
            SourceInvoices = candidate == null ? new() : await GetSourceInvoicesAsync(candidate.PurchaseOrderId),
            ReceiptPhotos = candidate == null ? new() : await GetReceiptPhotosAsync(candidate.PurchaseOrderLineId),
            PurchasePrice = candidate?.AcceptedAmount,
            PurchaseDate = candidate?.AcceptedAt,
            CompanyEntityId = candidate == null ? null : await context.PurchaseOrders
                .Where(order => order.Id == candidate.PurchaseOrderId)
                .Select(order => (int?)order.BuyerCompanyEntityId).SingleOrDefaultAsync(),
            AllModels = await context.AssetModels.Include(m => m.Category).ToListAsync(),
            AllLocations = await context.Locations.ToListAsync(),
            AllCompanyEntities = await context.CompanyEntities.ToListAsync(),
            AllVendors = await context.Vendors.ToListAsync(),
            AllUsers = await context.Users.ToListAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateAssetViewModel model)
    {
        AssetCandidate? candidate = null;
        if (model.AssetCandidateId.HasValue)
        {
            candidate = await FindCandidateAsync(model.AssetCandidateId.Value);
            if (candidate == null || candidate.Status != AssetCandidateStatus.ConfirmedForRegistration ||
                await context.Assets.AnyAsync(asset => asset.AssetCandidateId == candidate.Id))
            {
                ModelState.AddModelError(string.Empty, "The asset candidate is not available for registration.");
            }
            else if (candidate.Currency != "CNY")
            {
                ModelState.AddModelError(string.Empty, "The asset candidate must be denominated in CNY for registration.");
            }
            else
            {
                var buyerId = await context.PurchaseOrders
                    .Where(order => order.Id == candidate.PurchaseOrderId)
                    .Select(order => (int?)order.BuyerCompanyEntityId).SingleOrDefaultAsync();
                if (model.PurchasePrice != candidate.AcceptedAmount || model.CompanyEntityId != buyerId ||
                    model.PurchaseDate?.Date != candidate.AcceptedAt.Date)
                    ModelState.AddModelError(string.Empty, "The candidate's purchase amount, date and buyer cannot be changed during registration.");
            }
            model.Candidate = candidate;
            model.BuyerCompanyName = candidate?.BuyerCompanyName;
            model.SourceInvoices = candidate == null ? new() : await GetSourceInvoicesAsync(candidate.PurchaseOrderId);
            model.ReceiptPhotos = candidate == null ? new() : await GetReceiptPhotosAsync(candidate.PurchaseOrderLineId);
            if (!string.IsNullOrWhiteSpace(model.InvoiceFileUrl))
                ModelState.AddModelError(nameof(model.InvoiceFileUrl), "Procurement-linked assets use the purchase order invoice; do not upload a duplicate.");
            if (model.IsReimbursed)
                ModelState.AddModelError(nameof(model.IsReimbursed), "Procurement assets do not use employee reimbursement status.");
        }
        if (candidate != null && model.VendorId.HasValue)
            ModelState.AddModelError(nameof(model.VendorId), "The supplier is linked from the purchase order; do not select a separate IT vendor.");

        if (!string.IsNullOrWhiteSpace(model.InvoiceFileUrl) &&
            !assetFiles.IsExistingFile(
                model.InvoiceFileUrl,
                AssetFileService.AssetInvoiceFolder,
                isVault: true))
        {
            ModelState.AddModelError(nameof(model.InvoiceFileUrl), "The invoice file is invalid.");
        }

        if (ModelState.IsValid)
        {
            try { await currencyService.NormalizeAndValidateAmountAsync("CNY", model.PurchasePrice ?? 0m, "Purchase price", allowZero: true); }
            catch (InvalidOperationException exception) { ModelState.AddModelError(nameof(model.PurchasePrice), exception.Message); }
        }

        if (ModelState.IsValid)
        {
            var assetTag = await documentSequenceService.NextAssetTagAsync();
            var asset = new Asset
            {
                Id = Guid.NewGuid(),
                AssetTag = assetTag,
                SerialNumber = model.SerialNumber,
                ModelId = model.ModelId,
                Status = model.Status,
                AssigneeId = model.AssigneeId,
                LocationId = model.LocationId,
                CompanyEntityId = model.CompanyEntityId,
                PurchaseDate = model.PurchaseDate,
                PurchasePrice = model.PurchasePrice,
                Currency = "CNY",
                AssetCandidateId = candidate?.Id,
                VendorId = model.VendorId,
                WarrantyExpireDate = model.WarrantyExpireDate,
                InvoiceFileUrl = model.InvoiceFileUrl,
                IsReimbursed = model.IsReimbursed,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            context.Assets.Add(asset);

            var user = await userManager.GetUserAsync(User);
            await LogHistory(asset.Id, "CREATE", null, null, user?.Id ?? "System", "Asset created.");
            if (!string.IsNullOrEmpty(model.AssigneeId))
            {
                await LogHistory(asset.Id, "ASSIGN", "AssigneeId", null, user?.Id ?? "System", "Assigned during creation.");
            }

            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        model.AllModels = await context.AssetModels.Include(m => m.Category).ToListAsync();
        model.AllLocations = await context.Locations.ToListAsync();
        model.AllCompanyEntities = await context.CompanyEntities.ToListAsync();
        model.AllVendors = await context.Vendors.ToListAsync();
        model.AllUsers = await context.Users.ToListAsync();
        return this.StackView(model);
    }

    public async Task<IActionResult> Details(Guid id)
    {
        var asset = await context.Assets
            .Include(a => a.Model)
            .ThenInclude(m => m.Category)
            .Include(a => a.Assignee)
            .Include(a => a.Location)
            .Include(a => a.CompanyEntity)
            .Include(a => a.Vendor)
            .Include(a => a.AssetCandidate)
            .Include(a => a.Histories)
            .ThenInclude(h => h.Operator)
            .FirstOrDefaultAsync(a => a.Id == id);

        if (asset == null) return NotFound();

        return this.StackView(new DetailsViewModel
        {
            Asset = asset,
            SourceInvoices = asset.AssetCandidate == null ? new() : await GetSourceInvoicesAsync(asset.AssetCandidate.PurchaseOrderId),
            ReceiptPhotos = asset.AssetCandidate == null ? new() : await GetReceiptPhotosAsync(asset.AssetCandidate.PurchaseOrderLineId)
        });
    }

    public async Task<IActionResult> Edit(Guid id)
    {
        var asset = await context.Assets.Include(item => item.AssetCandidate)
            .SingleOrDefaultAsync(item => item.Id == id);
        if (asset == null) return NotFound();

        return this.StackView(new EditAssetViewModel
        {
            Id = asset.Id,
            AssetTag = asset.AssetTag,
            SerialNumber = asset.SerialNumber,
            ModelId = asset.ModelId,
            Status = asset.Status,
            AssigneeId = asset.AssigneeId,
            LocationId = asset.LocationId,
            CompanyEntityId = asset.CompanyEntityId,
            PurchaseDate = asset.PurchaseDate,
            PurchasePrice = asset.PurchasePrice,
            Currency = asset.Currency,
            ProcurementSupplierName = asset.AssetCandidate?.SupplierName,
            IsProcurementAsset = asset.AssetCandidateId.HasValue,
            SourceInvoices = asset.AssetCandidate == null ? new() : await GetSourceInvoicesAsync(asset.AssetCandidate.PurchaseOrderId),
            VendorId = asset.VendorId,
            WarrantyExpireDate = asset.WarrantyExpireDate,
            InvoiceFileUrl = asset.InvoiceFileUrl,
            IsReimbursed = asset.IsReimbursed,
            AllModels = await context.AssetModels.Include(m => m.Category).ToListAsync(),
            AllLocations = await context.Locations.ToListAsync(),
            AllCompanyEntities = await context.CompanyEntities.ToListAsync(),
            AllVendors = await context.Vendors.ToListAsync(),
            AllUsers = await context.Users.ToListAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(EditAssetViewModel model)
    {
        var asset = await context.Assets.Include(item => item.AssetCandidate)
            .SingleOrDefaultAsync(item => item.Id == model.Id);
        if (asset == null) return NotFound();

        if (await context.Assets.AnyAsync(a => a.AssetTag == model.AssetTag && a.Id != model.Id))
        {
            ModelState.AddModelError(nameof(model.AssetTag), "Asset tag already exists.");
        }
        if (asset.AssetCandidateId.HasValue && model.VendorId != asset.VendorId)
            ModelState.AddModelError(nameof(model.VendorId), "The supplier is linked from the purchase order.");
        if (asset.AssetCandidateId.HasValue &&
            (asset.PurchasePrice != model.PurchasePrice || asset.CompanyEntityId != model.CompanyEntityId ||
             asset.PurchaseDate != model.PurchaseDate))
        {
            ModelState.AddModelError(string.Empty, "The purchase amount, date and buyer of a registered candidate cannot be changed.");
        }

        if (asset.AssetCandidateId.HasValue)
        {
            if (model.IsReimbursed != asset.IsReimbursed)
                ModelState.AddModelError(nameof(model.IsReimbursed), "Procurement assets do not use employee reimbursement status.");
            if (!string.IsNullOrWhiteSpace(model.InvoiceFileUrl) && model.InvoiceFileUrl != asset.InvoiceFileUrl)
                ModelState.AddModelError(nameof(model.InvoiceFileUrl), "Procurement-linked assets use the purchase order invoice; do not upload a duplicate.");
        }
        else if (!assetFiles.IsValidReplacement(
                     model.InvoiceFileUrl,
                     asset.InvoiceFileUrl,
                     AssetFileService.AssetInvoiceFolder,
                     isVault: true))
        {
            ModelState.AddModelError(nameof(model.InvoiceFileUrl), "The invoice file is invalid.");
        }

        if (ModelState.IsValid)
        {
            try { await currencyService.ValidateAmountScaleAsync(asset.Currency, model.PurchasePrice ?? 0m, "Purchase price", allowZero: true); }
            catch (InvalidOperationException exception) { ModelState.AddModelError(nameof(model.PurchasePrice), exception.Message); }
        }

        if (ModelState.IsValid)
        {
            var user = await userManager.GetUserAsync(User);
            var userId = user?.Id ?? "System";

            // Track changes for history
            if (asset.AssetTag != model.AssetTag) await LogHistory(asset.Id, "UPDATE", "AssetTag", asset.AssetTag, userId, "Updated asset tag.");
            if (asset.SerialNumber != model.SerialNumber) await LogHistory(asset.Id, "UPDATE", "SerialNumber", asset.SerialNumber, userId, "Updated serial number.");
            if (asset.ModelId != model.ModelId) await LogHistory(asset.Id, "UPDATE", "ModelId", asset.ModelId.ToString(), userId, "Updated model.");
            if (asset.Status != model.Status) await LogHistory(asset.Id, "UPDATE", "Status", asset.Status.ToString(), userId, "Updated status.");
            if (asset.LocationId != model.LocationId) await LogHistory(asset.Id, "UPDATE", "LocationId", asset.LocationId?.ToString(), userId, "Updated location.");
            if (asset.CompanyEntityId != model.CompanyEntityId) await LogHistory(asset.Id, "UPDATE", "CompanyEntityId", asset.CompanyEntityId?.ToString(), userId, "Updated company entity.");
            if (asset.PurchaseDate != model.PurchaseDate) await LogHistory(asset.Id, "UPDATE", "PurchaseDate", asset.PurchaseDate?.ToString(), userId, "Updated purchase date.");
            if (asset.PurchasePrice != model.PurchasePrice) await LogHistory(asset.Id, "UPDATE", "PurchasePrice", asset.PurchasePrice?.ToString(), userId, "Updated purchase price.");
            if (asset.VendorId != model.VendorId) await LogHistory(asset.Id, "UPDATE", "VendorId", asset.VendorId?.ToString(), userId, "Updated vendor.");
            if (asset.WarrantyExpireDate != model.WarrantyExpireDate) await LogHistory(asset.Id, "UPDATE", "WarrantyExpireDate", asset.WarrantyExpireDate?.ToString(), userId, "Updated warranty expire date.");
            if (asset.InvoiceFileUrl != model.InvoiceFileUrl) await LogHistory(asset.Id, "UPDATE", "InvoiceFileUrl", asset.InvoiceFileUrl, userId, "Updated invoice file.");
            if (asset.IsReimbursed != model.IsReimbursed) await LogHistory(asset.Id, "UPDATE", "IsReimbursed", asset.IsReimbursed.ToString(), userId, "Updated reimbursement status.");
            if (asset.AssigneeId != model.AssigneeId) await LogHistory(asset.Id, "UPDATE", "AssigneeId", asset.AssigneeId, userId, "Updated assignee.");

            asset.AssetTag = model.AssetTag;
            asset.SerialNumber = model.SerialNumber;
            asset.ModelId = model.ModelId;
            asset.Status = model.Status;
            asset.AssigneeId = model.AssigneeId;
            asset.LocationId = model.LocationId;
            asset.CompanyEntityId = model.CompanyEntityId;
            asset.PurchaseDate = model.PurchaseDate;
            asset.PurchasePrice = model.PurchasePrice;
            asset.VendorId = model.VendorId;
            asset.WarrantyExpireDate = model.WarrantyExpireDate;
            asset.InvoiceFileUrl = model.InvoiceFileUrl;
            asset.IsReimbursed = model.IsReimbursed;
            asset.UpdatedAt = DateTime.UtcNow;

            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        model.AllModels = await context.AssetModels.Include(m => m.Category).ToListAsync();
        model.AllLocations = await context.Locations.ToListAsync();
        model.AllCompanyEntities = await context.CompanyEntities.ToListAsync();
        model.AllVendors = await context.Vendors.ToListAsync();
        model.AllUsers = await context.Users.ToListAsync();
        model.ProcurementSupplierName = asset.AssetCandidate?.SupplierName;
        model.IsProcurementAsset = asset.AssetCandidateId.HasValue;
        model.SourceInvoices = asset.AssetCandidate == null ? new() : await GetSourceInvoicesAsync(asset.AssetCandidate.PurchaseOrderId);
        return this.StackView(model);
    }

    public async Task<IActionResult> Assign(Guid id)
    {
        var asset = await context.Assets
            .Include(a => a.Model)
            .FirstOrDefaultAsync(a => a.Id == id);
        if (asset == null) return NotFound();

        if (asset.Status != AssetStatus.Idle)
        {
            return BadRequest("Asset is not in idle status and cannot be assigned.");
        }

        return this.StackView(new AssignAssetViewModel
        {
            AssetId = asset.Id,
            AssetTag = asset.AssetTag,
            ModelName = asset.Model.ModelName,
            AllUsers = await context.Users.ToListAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Assign(AssignAssetViewModel model)
    {
        var asset = await context.Assets.FindAsync(model.AssetId);
        if (asset == null) return NotFound();

        if (asset.Status != AssetStatus.Idle)
        {
            return BadRequest("Asset is not in idle status and cannot be assigned.");
        }

        if (ModelState.IsValid)
        {
            var user = await userManager.GetUserAsync(User);
            var userId = user?.Id ?? "System";

            asset.Status = AssetStatus.PendingAccept;
            asset.AssigneeId = model.AssigneeId;
            asset.UpdatedAt = DateTime.UtcNow;

            await LogHistory(asset.Id, "ASSIGN", "AssigneeId", null, userId, $"Assigned to user {model.AssigneeId}. Notes: {model.Notes}");

            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        model.AllUsers = await context.Users.ToListAsync();
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Return(Guid id, int? locationId, string? reason)
    {
        var asset = await context.Assets.FindAsync(id);
        if (asset == null) return NotFound();

        if (asset.Status != AssetStatus.InUse && asset.Status != AssetStatus.PendingAccept)
        {
            return BadRequest("Asset is not in use or pending accept and cannot be returned.");
        }

        var user = await userManager.GetUserAsync(User);
        var userId = user?.Id ?? "System";

        asset.Status = AssetStatus.Idle;
        asset.AssigneeId = null;
        if (locationId.HasValue)
        {
            asset.LocationId = locationId.Value;
        }
        asset.UpdatedAt = DateTime.UtcNow;

        await LogHistory(asset.Id, "RETURN", "Status", AssetStatus.InUse.ToString(), userId, $"Returned to stock. Reason: {reason}");

        await context.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }

    private async Task LogHistory(Guid assetId, string actionType, string? fieldName, string? oldValue, string operatorId, string? reason)
    {
        var asset = await context.Assets.FindAsync(assetId);
        var newValue = fieldName switch
        {
            "AssetTag" => asset?.AssetTag,
            "SerialNumber" => asset?.SerialNumber,
            "ModelId" => asset?.ModelId.ToString(),
            "Status" => asset?.Status.ToString(),
            "AssigneeId" => asset?.AssigneeId,
            "LocationId" => asset?.LocationId?.ToString(),
            "CompanyEntityId" => asset?.CompanyEntityId?.ToString(),
            "PurchaseDate" => asset?.PurchaseDate?.ToString(),
            "PurchasePrice" => asset?.PurchasePrice?.ToString(),
            "VendorId" => asset?.VendorId?.ToString(),
            "WarrantyExpireDate" => asset?.WarrantyExpireDate?.ToString(),
            "InvoiceFileUrl" => asset?.InvoiceFileUrl,
            "IsReimbursed" => asset?.IsReimbursed.ToString(),
            _ => null
        };

        var history = new AssetHistory
        {
            AssetId = assetId,
            ActionType = actionType,
            FieldName = fieldName,
            OldValue = oldValue,
            NewValue = newValue,
            OperatorId = operatorId,
            Reason = reason,
            Timestamp = DateTime.UtcNow
        };
        context.AssetHistories.Add(history);
    }

    [HttpGet]
    public async Task<IActionResult> DownloadInvoice(Guid id)
    {
        var asset = await context.Assets.FindAsync(id);
        if (asset == null || string.IsNullOrWhiteSpace(asset.InvoiceFileUrl))
            return NotFound();

        var url = assetFiles.GetInternetUrl(asset.InvoiceFileUrl);
        return string.IsNullOrEmpty(url) ? NotFound() : Redirect(url);
    }

    [HttpGet]
    public async Task<IActionResult> GetModels()
    {
        var models = await context.AssetModels
            .Include(m => m.Category)
            .OrderBy(m => m.Category.Name)
            .ThenBy(m => m.ModelName)
            .ToListAsync();
        return Json(models.Select(m => new { m.Id, m.ModelName, CategoryName = m.Category.Name }));
    }

    [HttpGet]
    public async Task<IActionResult> GetLocations()
    {
        var locations = await context.Locations
            .OrderBy(l => l.Name)
            .ToListAsync();
        return Json(locations.Select(l => new { l.Id, l.Name }));
    }

    [HttpGet]
    public async Task<IActionResult> GetCompanyEntities()
    {
        var entities = await context.CompanyEntities
            .OrderBy(e => e.CompanyName)
            .ToListAsync();
        return Json(entities.Select(e => new { e.Id, e.CompanyName }));
    }

    [HttpGet]
    public async Task<IActionResult> GetVendors()
    {
        var vendors = await context.Vendors
            .OrderBy(v => v.Name)
            .ToListAsync();
        return Json(vendors.Select(v => new { v.Id, v.Name }));
    }

    [HttpGet]
    public async Task<IActionResult> GetUsers()
    {
        var users = await context.Users
            .OrderBy(u => u.DisplayName)
            .ToListAsync();
        return Json(users.Select(u => new { u.Id, u.DisplayName }));
    }

    [HttpGet]
    public async Task<IActionResult> GetCategories()
    {
        var categories = await context.AssetCategories
            .OrderBy(c => c.Name)
            .ToListAsync();
        return Json(categories.Select(c => new { c.Id, c.Name }));
    }

    // Category Management
    public async Task<IActionResult> Categories()
    {
        return this.StackView(new ManageCategoriesViewModel
        {
            Categories = await context.AssetCategories
                .Include(c => c.Models)
                .ToListAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateCategory(ManageCategoriesViewModel model)
    {
        if (!string.IsNullOrWhiteSpace(model.NewName) && !string.IsNullOrWhiteSpace(model.NewCode))
        {
            context.AssetCategories.Add(new AssetCategory { Name = model.NewName, Code = model.NewCode });
            await context.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Categories));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCategory(int id)
    {
        var category = await context.AssetCategories
            .Include(c => c.Models)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (category == null)
        {
            return NotFound();
        }

        if (category.Models.Any())
        {
            return BadRequest("Cannot delete a category that is being used by asset models.");
        }

        context.AssetCategories.Remove(category);
        await context.SaveChangesAsync();

        return RedirectToAction(nameof(Categories));
    }

    // Model Management
    public async Task<IActionResult> Models()
    {
        return this.StackView(new ManageModelsViewModel
        {
            Models = await context.AssetModels.Include(m => m.Category).ToListAsync(),
            AllCategories = await context.AssetCategories.ToListAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateModel(ManageModelsViewModel model)
    {
        if (ModelState.IsValid)
        {
            context.AssetModels.Add(new AssetModel
            {
                CategoryId = model.NewCategoryId,
                Brand = model.NewBrand,
                ModelName = model.NewModelName,
                Specs = model.NewSpecs
            });
            await context.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Models));
    }

    // Location Management
    public async Task<IActionResult> Locations()
    {
        return this.StackView(new ManageLocationsViewModel
        {
            Locations = await context.Locations.ToListAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateLocation(ManageLocationsViewModel model)
    {
        if (!string.IsNullOrWhiteSpace(model.NewName))
        {
            context.Locations.Add(new Location { Name = model.NewName });
            await context.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Locations));
    }

    // Vendor Management
    public async Task<IActionResult> Vendors()
    {
        return this.StackView(new ManageVendorsViewModel
        {
            Vendors = await context.Vendors.ToListAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateVendor(ManageVendorsViewModel model)
    {
        if (!string.IsNullOrWhiteSpace(model.NewName))
        {
            context.Vendors.Add(new Vendor { Name = model.NewName, ContactInfo = model.NewContactInfo });
            await context.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Vendors));
    }
}
