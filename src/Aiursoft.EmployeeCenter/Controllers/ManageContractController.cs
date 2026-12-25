using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ContractViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanViewContractHistory)]
[LimitPerMin]
public class ManageContractController(
    EmployeeCenterDbContext context,
    StorageService storageService,
    OcrService ocrService,
    ILogger<ManageContractController> logger,
    LegacyCutoverPolicy cutoverPolicy)
    : Controller
{
    private async Task<List<SelectListItem>> GetFolderSelectList(int? selectedId, int? excludeId = null)
    {
        var folders = await context.ContractFolders.ToListAsync();
        return folders
            .Where(f => f.Id != excludeId)
            .Select(f => new SelectListItem
            {
                Text = f.Name,
                Value = f.Id.ToString(),
                Selected = f.Id == selectedId
            })
            .ToList();
    }

    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Legal",
        CascadedLinksIcon = "scale",
        CascadedLinksOrder = 5,
        LinkText = "Manage Contracts",
        LinkOrder = 1)]
    public async Task<IActionResult> Index(int? id)
    {
        var currentFolder = id.HasValue
            ? await context.ContractFolders.FindAsync(id.Value)
            : null;

        var contracts = await context.Contracts
            .Include(c => c.CollectionChannels)
            .Where(c => c.FolderId == id)
            .OrderByDescending(c => c.CreateTime)
            .ToListAsync();

        var subFolders = await context.ContractFolders
            .Where(f => f.ParentFolderId == id)
            .OrderBy(f => f.Name)
            .ToListAsync();

        return this.StackView(new ManageViewModel
        {
            FolderId = id,
            CurrentFolder = currentFolder,
            SubFolders = subFolders,
            Contracts = contracts
        });
    }

    public async Task<IActionResult> Finance(int id)
    {
        var contract = await context.Contracts
            .Include(c => c.CollectionChannels)
            .ThenInclude(cc => cc.Payer)
            .Include(c => c.CollectionChannels)
            .ThenInclude(cc => cc.Payee)
            .Include(c => c.CollectionChannels)
            .ThenInclude(cc => cc.Records)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (contract == null)
        {
            return NotFound();
        }

        var model = new FinanceDetailsViewModel
        {
            Contract = contract,
            TotalExpectedIncome = contract.CollectionChannels
                .Where(cc => cc.Payee?.HasLedger == true)
                .SelectMany(cc => cc.Records)
                .Where(r => r.Status != CollectionRecordStatus.Cancelled)
                .Sum(r => r.ExpectedAmount),
            TotalActualIncome = contract.CollectionChannels
                .Where(cc => cc.Payee?.HasLedger == true)
                .SelectMany(cc => cc.Records)
                .Sum(r => r.ActualAmount),
            TotalExpectedExpense = contract.CollectionChannels
                .Where(cc => cc.Payer?.HasLedger == true)
                .SelectMany(cc => cc.Records)
                .Where(r => r.Status != CollectionRecordStatus.Cancelled)
                .Sum(r => r.ExpectedAmount),
            TotalActualExpense = contract.CollectionChannels
                .Where(cc => cc.Payer?.HasLedger == true)
                .SelectMany(cc => cc.Records)
                .Sum(r => r.ActualAmount),
            Currency = contract.CollectionChannels.FirstOrDefault()?.Currency ?? "CNY"
        };

        return this.StackView(model);
    }

    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Finance",
        CascadedLinksIcon = "dollar-sign",
        CascadedLinksOrder = 5,
        LinkText = "Contract Finance Statistics",
        LinkOrder = 1)]
    public async Task<IActionResult> FinanceStats()
    {
        var contracts = await context.Contracts
            .Include(c => c.CollectionChannels)
            .ThenInclude(cc => cc.Payer)
            .Include(c => c.CollectionChannels)
            .ThenInclude(cc => cc.Payee)
            .Include(c => c.CollectionChannels)
            .ThenInclude(cc => cc.Records)
            .ToListAsync();

        var model = new FinanceStatsViewModel
        {
            Summaries = contracts
                .Where(c => c.CollectionChannels.Any())
                .Select(c => new ContractFinanceSummary
                {
                    Contract = c,
                    TotalExpectedIncome = c.CollectionChannels
                        .Where(cc => cc.Payee?.HasLedger == true)
                        .SelectMany(cc => cc.Records)
                        .Where(r => r.Status != CollectionRecordStatus.Cancelled)
                        .Sum(r => r.ExpectedAmount),
                    TotalActualIncome = c.CollectionChannels
                        .Where(cc => cc.Payee?.HasLedger == true)
                        .SelectMany(cc => cc.Records)
                        .Sum(r => r.ActualAmount),
                    TotalExpectedExpense = c.CollectionChannels
                        .Where(cc => cc.Payer?.HasLedger == true)
                        .SelectMany(cc => cc.Records)
                        .Where(r => r.Status != CollectionRecordStatus.Cancelled)
                        .Sum(r => r.ExpectedAmount),
                    TotalActualExpense = c.CollectionChannels
                        .Where(cc => cc.Payer?.HasLedger == true)
                        .SelectMany(cc => cc.Records)
                        .Sum(r => r.ActualAmount),
                    Currency = c.CollectionChannels.FirstOrDefault()?.Currency ?? "CNY"
                })
                .ToList()
        };

        return this.StackView(model);
    }

    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> ImportZip(int? folderId)
    {
        ViewData["Folders"] = await GetFolderSelectList(folderId);
        return this.StackView(new ImportZipViewModel { FolderId = folderId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> ImportZip(ImportZipViewModel model)
    {
        if (ModelState.IsValid)
        {
            try
            {
                var physicalPath = storageService.GetFilePhysicalPath(model.ZipFilePath!, isVault: true);

                if (!System.IO.File.Exists(physicalPath))
                {
                    ModelState.AddModelError(nameof(model.ZipFilePath), "File upload failed or missing. Please re-upload.");
                    ViewData["Folders"] = await GetFolderSelectList(model.FolderId);
                    return this.StackView(model);
                }

                var importService = HttpContext.RequestServices.GetRequiredService<ContractImportService>();
                await using var stream = System.IO.File.OpenRead(physicalPath);
                var result = await importService.ImportFromZipAsync(stream, model.FolderId, model.IsPublic, model.Status);

                System.IO.File.Delete(physicalPath);

                if (result.Errors.Any())
                {
                    foreach (var error in result.Errors)
                    {
                        ModelState.AddModelError("", $"Failed to import: {error}");
                    }
                }

                if (result.FilesImported > 0)
                {
                    TempData["SuccessMessage"] = $"Imported {result.FilesImported} files into {result.FoldersCreated} folders.";
                }

                return RedirectToAction(nameof(Index), new { id = model.FolderId });
            }
            catch (ArgumentException)
            {
                return BadRequest();
            }
        }

        ViewData["Folders"] = await GetFolderSelectList(model.FolderId);
        return this.StackView(model);
    }

    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public IActionResult Create(int? folderId)
    {
        return this.StackView(new CreateViewModel { FolderId = folderId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Create(CreateViewModel model)
    {
        if (ModelState.IsValid)
        {
            var contract = new Contract
            {
                Name = model.Name,
                FilePath = model.FilePath!,
                Status = model.Status,
                IsPublic = model.IsPublic,
                CreateTime = DateTime.UtcNow,
                FolderId = model.FolderId
            };
            context.Contracts.Add(contract);
            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { id = model.FolderId });
        }

        return this.StackView(model);
    }

    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public IActionResult CreateFolder(int? id)
    {
        return this.StackView(new CreateFolderViewModel { ParentFolderId = id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> CreateFolder(CreateFolderViewModel model)
    {
        if (ModelState.IsValid)
        {
            var folder = new ContractFolder
            {
                Name = model.Name,
                ParentFolderId = model.ParentFolderId
            };
            context.ContractFolders.Add(folder);
            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { id = model.ParentFolderId });
        }
        return this.StackView(model);
    }

    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Edit(int id)
    {
        var contract = await context.Contracts
            .FirstOrDefaultAsync(c => c.Id == id);
        if (contract == null) return NotFound();

        ViewData["Folders"] = await GetFolderSelectList(contract.FolderId);
        return this.StackView(new EditViewModel
        {
            Id = contract.Id,
            Name = contract.Name,
            Status = contract.Status,
            IsPublic = contract.IsPublic,
            FolderId = contract.FolderId
        });
    }

    /// <summary>
    /// Browse folders to select a destination for a contract.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Move(int id, int? browseFolderId)
    {
        var contract = await context.Contracts.FindAsync(id);
        if (contract == null)
        {
            return NotFound();
        }

        var browseFolder = browseFolderId.HasValue
            ? await context.ContractFolders.FindAsync(browseFolderId.Value)
            : null;

        if (browseFolderId.HasValue && browseFolder == null)
        {
            return NotFound();
        }

        var subFolders = await context.ContractFolders
            .Where(f => f.ParentFolderId == browseFolderId)
            .OrderBy(f => f.Name)
            .ToListAsync();

        var breadcrumb = new List<ContractFolder>();
        if (browseFolder != null)
        {
            var ancestor = browseFolder.ParentFolderId.HasValue
                ? await context.ContractFolders.FindAsync(browseFolder.ParentFolderId.Value)
                : null;

            while (ancestor != null)
            {
                breadcrumb.Insert(0, ancestor);
                ancestor = ancestor.ParentFolderId.HasValue
                    ? await context.ContractFolders.FindAsync(ancestor.ParentFolderId.Value)
                    : null;
            }
        }

        return this.StackView(new MoveViewModel
        {
            ContractId = contract.Id,
            ContractName = contract.Name,
            BrowseFolderId = browseFolderId,
            BrowseFolder = browseFolder,
            SubFolders = subFolders,
            Breadcrumb = breadcrumb
        });
    }

    /// <summary>
    /// Move a contract to the selected folder. A null target means the root folder.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    [ActionName("Move")]
    public async Task<IActionResult> MoveConfirmed(int id, int? targetFolderId)
    {
        var contract = await context.Contracts.FindAsync(id);
        if (contract == null)
        {
            return NotFound();
        }

        if (targetFolderId.HasValue &&
            !await context.ContractFolders.AnyAsync(f => f.Id == targetFolderId.Value))
        {
            return NotFound();
        }

        contract.FolderId = targetFolderId;
        await context.SaveChangesAsync();

        logger.LogInformation(
            "Contract '{ContractId}' moved to folder '{FolderId}' by user '{UserName}'.",
            id,
            targetFolderId,
            User.Identity?.Name);

        return RedirectToAction(nameof(Index), new { id = targetFolderId });
    }

    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> EditFolder(int id)
    {
        var folder = await context.ContractFolders.FindAsync(id);
        if (folder == null) return NotFound();

        ViewData["Folders"] = await GetFolderSelectList(folder.ParentFolderId, excludeId: folder.Id);
        return this.StackView(new EditFolderViewModel
        {
            Id = folder.Id,
            Name = folder.Name,
            ParentFolderId = folder.ParentFolderId
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> EditFolder(EditFolderViewModel model)
    {
        if (ModelState.IsValid)
        {
            var folder = await context.ContractFolders.FindAsync(model.Id);
            if (folder == null) return NotFound();

            if (await IsFolderChildOf(folder.Id, model.ParentFolderId))
            {
                ModelState.AddModelError(nameof(model.ParentFolderId), "Cannot move a folder to its own child!");
                ViewData["Folders"] = await GetFolderSelectList(model.ParentFolderId, excludeId: folder.Id);
                return this.StackView(model);
            }

            folder.Name = model.Name;
            folder.ParentFolderId = model.ParentFolderId;
            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { id = folder.ParentFolderId });
        }
        ViewData["Folders"] = await GetFolderSelectList(model.ParentFolderId, excludeId: model.Id);
        return this.StackView(model);
    }

    private async Task<bool> IsFolderChildOf(int sourceFolderId, int? targetFolderId)
    {
        if (targetFolderId == null) return false;
        if (sourceFolderId == targetFolderId) return true;

        var targetFolder = await context.ContractFolders.FindAsync(targetFolderId.Value);
        if (targetFolder == null) return false;

        return await IsFolderChildOf(sourceFolderId, targetFolder.ParentFolderId);
    }

    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> OcrResults(int id)
    {
        var contract = await context.Contracts
            .FirstOrDefaultAsync(c => c.Id == id);
        if (contract == null) return NotFound();

        var ocrResult = await context.ContractOcrResults
            .FirstOrDefaultAsync(r => r.ContractId == id);

        return this.StackView(new OcrPreviewViewModel
        {
            Contract = contract,
            PlainText = ocrResult?.PlainText,
            JsonResult = ocrResult?.JsonResult
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> ResetOcr(int id)
    {
        var contract = await context.Contracts.FindAsync(id);
        if (contract == null) return NotFound();

        var existingResult = await context.ContractOcrResults
            .FirstOrDefaultAsync(r => r.ContractId == id);
        if (existingResult != null)
        {
            context.ContractOcrResults.Remove(existingResult);
        }

        contract.OcrAttemptCount = 0;
        contract.EmptyResultCount = 0;
        contract.LastOcrAttemptTime = null;
        await context.SaveChangesAsync();

        await ocrService.ProcessContractOcrAsync(id);

        return RedirectToAction(nameof(OcrResults), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Edit(EditViewModel model)
    {
        if (ModelState.IsValid)
        {
            var contract = await context.Contracts.FindAsync(model.Id);
            if (contract == null) return NotFound();

            contract.Name = model.Name;
            contract.Status = model.Status;
            contract.IsPublic = model.IsPublic;
            contract.FolderId = model.FolderId;

            if (!string.IsNullOrWhiteSpace(model.FilePath))
            {
                contract.FilePath = model.FilePath;
            }

            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { id = contract.FolderId });
        }
        ViewData["Folders"] = await GetFolderSelectList(model.FolderId);
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Delete(int id)
    {
        var contract = await context.Contracts.FindAsync(id);
        if (contract != null)
        {
            if (!await cutoverPolicy.AreWritesEnabledAsync(LegacyMigrationSourceKind.CollectionRecord) &&
                await context.CollectionChannels.AsNoTracking().AnyAsync(channel => channel.ContractId == id))
                return Conflict("This contract is referenced by frozen legacy collection data and cannot be deleted.");
            var folderId = contract.FolderId;
            context.Contracts.Remove(contract);
            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { id = folderId });
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> DeleteFolder(int id)
    {
        var folder = await context.ContractFolders
            .Include(f => f.SubFolders)
            .Include(f => f.Contracts)
            .FirstOrDefaultAsync(f => f.Id == id);

        if (folder != null)
        {
            if (folder.SubFolders.Any() || folder.Contracts.Any())
            {
                return BadRequest("Folder is not empty.");
            }
            var parentId = folder.ParentFolderId;
            context.ContractFolders.Remove(folder);
            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { id = parentId });
        }
        return NotFound();
    }
}
