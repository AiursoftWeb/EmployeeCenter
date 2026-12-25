using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.BillingViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Billing;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class SalesContractsController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    BillingService billingService,
    AttachmentService attachmentService,
    AttachmentAccessService attachmentAccessService,
    StorageService storageService,
    CurrencyService currencyService) : Controller
{
    [HttpGet]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Project Billing", CascadedLinksIcon = "file-text", CascadedLinksOrder = 3, LinkText = "Sales Contracts", LinkOrder = 1)]
    [FinancePageTitle("Sales Contracts")]
    public async Task<IActionResult> Index()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canManage = await HasPermissionAsync(AppPermissionNames.CanManageSalesContracts);
        var contracts = await dbContext.SalesContracts.AsNoTracking()
            .Include(item => item.Project)
            .Include(item => item.Customer)
            .Where(item => canManage || item.OwnerId == user.Id || item.Project!.CreatedById == user.Id || item.Project.ManagerId == user.Id || item.Project.Members.Any(member => member.UserId == user.Id && member.IsActive))
            .OrderByDescending(item => item.CreationTime).ToListAsync();
        return this.StackView(new SalesContractIndexViewModel { Contracts = contracts });
    }

    [HttpGet, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    [FinancePageTitle("Create Sales Contract")]
    public async Task<IActionResult> Create()
    {
        var model = new SalesContractEditorViewModel();
        await PopulateEditorAsync(model);
        return this.StackView(model);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    [FinancePageTitle("Create Sales Contract")]
    public async Task<IActionResult> Create(SalesContractEditorViewModel model)
    {
        if (!ModelState.IsValid) { await PopulateEditorAsync(model); return this.StackView(model); }
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            var contract = await billingService.CreateContractAsync(model.ContractNo, model.Name, model.ProjectId,
                model.SellerCompanyEntityId, model.CustomerId, model.ArchiveContractId, model.Currency,
                model.ContractAmount, PercentageToRate(model.TaxRate), model.TaxIncluded, model.InvoiceTitle, model.PaymentTerms,
                model.SignedAt, model.EffectiveUntil, model.OwnerId, user,
                await HasPermissionAsync(AppPermissionNames.CanViewContractHistory));
            return RedirectToAction(nameof(Details), new { id = contract.Id });
        }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await PopulateEditorAsync(model);
            return this.StackView(model);
        }
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var access = await AccessAsync();
        var contract = await dbContext.SalesContracts.AsNoTracking()
            .Include(item => item.Project)!.ThenInclude(project => project!.Customer)
            .Include(item => item.Customer).Include(item => item.SellerCompanyEntity).Include(item => item.ArchiveContract)
            .Include(item => item.Owner).Include(item => item.InvoicePlans).ThenInclude(plan => plan.ProjectNode)
            .Include(item => item.InvoiceApplications).ThenInclude(application => application.InvoicePlan)!.ThenInclude(plan => plan!.ProjectNode)
            .Include(item => item.InvoiceApplications).ThenInclude(application => application.SalesInvoices)
            .Include(item => item.InvoiceApplications).ThenInclude(application => application.ApprovalTasks)
            .SingleOrDefaultAsync(item => item.Id == id);
        if (contract == null) return NotFound();
        if (!await attachmentAccessService.CanReadOwnerAsync(
                AttachmentOwnerType.SalesContract, id.ToString(), user, access)) return NotFound();
        var canManage = access.CanManageSalesContracts;
        var canViewPrivateArchives = await HasPermissionAsync(AppPermissionNames.CanViewContractHistory);
        if (contract.ArchiveContract is { IsPublic: false } && !canViewPrivateArchives)
        {
            contract.ArchiveContract = null;
        }
        var visibleApplications = contract.InvoiceApplications
            .Where(application => CanReadApplicationSummary(application, user.Id, access))
            .ToList();
        var effectiveNodes = await dbContext.ProjectNodes.AsNoTracking()
            .Where(node => node.ProjectId == contract.ProjectId &&
                node.Status != ProjectNodeStatus.Cancelled && node.Status != ProjectNodeStatus.Skipped)
            .OrderBy(node => node.Sequence).ThenBy(node => node.Id).ToListAsync();
        var usedNodeIds = contract.InvoicePlans.Where(plan => plan.ProjectNodeId.HasValue)
            .Select(plan => plan.ProjectNodeId!.Value).ToHashSet();
        var duplicateNodeIds = contract.InvoicePlans.Where(plan => plan.ProjectNodeId.HasValue)
            .GroupBy(plan => plan.ProjectNodeId!.Value)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        var referencedPlanIds = contract.InvoiceApplications.Where(application => application.InvoicePlanId.HasValue)
            .Select(application => application.InvoicePlanId!.Value).ToHashSet();
        var currencyDecimalPlaces = await CurrencyDecimalPlacesAsync(contract.Currency);
        var billingLimit = BillingService.GetBillingLimit(
            contract.ContractAmount, contract.TaxRate, contract.TaxIncluded, currencyDecimalPlaces);
        var plannedTotal = contract.InvoicePlans.Sum(plan => plan.PlannedAmount);
        var linkedEffectiveNodeIds = contract.InvoicePlans
            .Where(plan => plan.ProjectNodeId.HasValue && plan.ProjectNode != null &&
                           BillingService.IsEffectiveNodeStatus(plan.ProjectNode.Status) &&
                           plan.ProjectNode.ProjectId == contract.ProjectId)
            .Select(plan => plan.ProjectNodeId!.Value).ToList();
        var hasValidNodeCoverage = contract.InvoicePlans.Count > 0 &&
            (!effectiveNodes.Any() || contract.InvoicePlans.All(plan => plan.ProjectNodeId.HasValue)) &&
            linkedEffectiveNodeIds.Count == contract.InvoicePlans.Count(plan => plan.ProjectNodeId.HasValue) &&
            linkedEffectiveNodeIds.Distinct().Count() == linkedEffectiveNodeIds.Count;
        var links = await dbContext.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
            .Where(link => link.OwnerType == AttachmentOwnerType.SalesContract && link.OwnerId == id.ToString() && link.RemovedAt == null)
            .OrderBy(link => link.Category).ToListAsync();
        return this.StackView(new SalesContractDetailsViewModel
        {
            Contract = contract,
            AvailableAmount = await billingService.ContractAvailableAmountAsync(id),
            BillingLimit = billingLimit,
            PlannedTotal = plannedTotal,
            HasValidNodeCoverage = hasValidNodeCoverage,
            Attachments = links,
            VisibleApplications = visibleApplications,
            AddAvailableNodes = effectiveNodes.Where(node => !usedNodeIds.Contains(node.Id)).ToList(),
            HasEffectiveProjectNodes = effectiveNodes.Count > 0,
            DuplicateProjectNodeIds = duplicateNodeIds,
            ReferencedPlanIds = referencedPlanIds,
            CurrencyDecimalPlaces = currencyDecimalPlaces,
            CanManage = canManage,
            AttachmentUploadUrl = canManage ? UploadUrl(user.Id) : null,
            PageTitle = contract.ContractNo
        });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    public async Task<IActionResult> AddPlan(Guid id, InvoicePlanViewModel model)
    {
        if (!ModelState.IsValid) return RedirectError(id, FirstModelError("Enter a valid invoice plan."));
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await billingService.AddInvoicePlanAsync(id, model.StageName, model.ProjectNodeId, model.PlannedAmount,
                model.PlannedInvoiceDate, model.ExpectedReceiptDate, model.TriggerDescription, user);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The contract invoice plans changed concurrently. Reload and try again."); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException) { return RedirectError(id, ex.Message); }
    }

    [HttpGet, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    public async Task<IActionResult> EditPlan(Guid id, long planId)
    {
        var contract = await dbContext.SalesContracts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id);
        if (contract == null) return NotFound();
        var plan = await dbContext.InvoicePlans.AsNoTracking().Include(item => item.ProjectNode)
            .SingleOrDefaultAsync(item => item.Id == planId && item.SalesContractId == id);
        if (plan == null) return NotFound();
        if (contract.Status != SalesContractStatus.Draft || plan.Status != InvoicePlanStatus.Draft)
            return RedirectError(id, "Only draft invoice plans on a draft contract can be edited.");
        if (await dbContext.InvoiceApplications.AsNoTracking().AnyAsync(item => item.InvoicePlanId == planId))
            return RedirectError(id, "This invoice plan is referenced by an invoice application and cannot be edited.");
        var model = new EditInvoicePlanViewModel
        {
            ContractId = contract.Id,
            PlanId = plan.Id,
            Version = plan.Version,
            StageName = plan.StageName,
            ProjectNodeId = plan.ProjectNodeId,
            PlannedAmount = plan.PlannedAmount,
            PlannedInvoiceDate = plan.PlannedInvoiceDate,
            ExpectedReceiptDate = plan.ExpectedReceiptDate,
            TriggerDescription = plan.TriggerDescription,
            ContractNo = contract.ContractNo,
            Currency = contract.Currency,
            CurrencyDecimalPlaces = await CurrencyDecimalPlacesAsync(contract.Currency)
        };
        await PopulateEditPlanAsync(model, contract, plan.ProjectNode);
        return this.StackView(model);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    public async Task<IActionResult> EditPlan(EditInvoicePlanViewModel model)
    {
        var contract = await dbContext.SalesContracts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == model.ContractId);
        if (contract == null) return NotFound();
        var currentPlan = await dbContext.InvoicePlans.AsNoTracking().Include(item => item.ProjectNode)
            .SingleOrDefaultAsync(item => item.Id == model.PlanId && item.SalesContractId == model.ContractId);
        if (currentPlan == null) return NotFound();
        var currentNode = currentPlan.ProjectNode;
        if (!ModelState.IsValid)
        {
            model.ContractNo = contract.ContractNo;
            model.Currency = contract.Currency;
            model.CurrencyDecimalPlaces = await CurrencyDecimalPlacesAsync(contract.Currency);
            await PopulateEditPlanAsync(model, contract, currentNode);
            return this.StackView(model);
        }
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await billingService.EditInvoicePlanAsync(model.ContractId, model.PlanId, model.Version, model.StageName,
                model.ProjectNodeId, model.PlannedAmount, model.PlannedInvoiceDate, model.ExpectedReceiptDate,
                model.TriggerDescription, user);
            return RedirectToAction(nameof(Details), new { id = model.ContractId });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException)
        {
            ModelState.AddModelError(string.Empty, "The invoice plan changed concurrently. Reload it and try again.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
        }
        model.ContractNo = contract.ContractNo;
        model.Currency = contract.Currency;
        model.CurrencyDecimalPlaces = await CurrencyDecimalPlacesAsync(contract.Currency);
        await PopulateEditPlanAsync(model, contract, currentNode);
        return this.StackView(model);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    public async Task<IActionResult> DeletePlan(Guid id, long planId, long version)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await billingService.DeleteInvoicePlanAsync(id, planId, version, user);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The invoice plan changed concurrently. Reload and try again."); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException) { return RedirectError(id, ex.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    public async Task<IActionResult> Activate(Guid id, long version)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { await billingService.ActivateContractAsync(id, version, user); return RedirectToAction(nameof(Details), new { id }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The contract changed concurrently."); }
        catch (InvalidOperationException ex) { return RedirectError(id, ex.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageSalesContracts)]
    public async Task<IActionResult> AddAttachment(Guid id, string storagePath, AttachmentCategory category)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync() : null;
        try
        {
            var attachment = await attachmentService.RegisterExistingAsync(storagePath, AttachmentStorageArea.Vault, Path.GetFileName(storagePath.Replace('\\', '/')), "application/octet-stream", user);
            await attachmentService.LinkAsync(attachment.Id, AttachmentOwnerType.SalesContract, id.ToString(), category, user, await AccessAsync());
            if (transaction != null) await transaction.CommitAsync();
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException or FileNotFoundException or DbUpdateException) { return RedirectError(id, ex.Message); }
    }

    [HttpGet]
    public async Task<IActionResult> Attachment(Guid id, Guid attachmentId)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { return Redirect(await attachmentService.GetAuthorizedDownloadUrlAsync(attachmentId, AttachmentOwnerType.SalesContract, id.ToString(), user, await AccessAsync())); }
        catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException) { return NotFound(); }
    }

    internal static decimal PercentageToRate(decimal percentage) => percentage / 100m;

    private async Task PopulateEditorAsync(SalesContractEditorViewModel model)
    {
        model.Projects = await dbContext.Projects.AsNoTracking().Include(item => item.Customer).Where(item => item.Status == ProjectStatus.Active && item.OwningCompanyEntityId != null).OrderBy(item => item.Code).ToListAsync();
        model.Companies = await dbContext.CompanyEntities.AsNoTracking().Where(item => item.IsActive && item.CanOwnProjects).OrderBy(item => item.CompanyName).ToListAsync();
        model.Customers = await dbContext.Customers.AsNoTracking().Include(item => item.CompanyEntity).Where(item => item.IsActive && item.CompanyEntity != null && item.CompanyEntity.IsActive && item.CompanyEntity.CanBeCustomer).OrderBy(item => item.CompanyEntity!.CompanyName).ToListAsync();
        var canViewPrivateArchives = await HasPermissionAsync(AppPermissionNames.CanViewContractHistory);
        model.Archives = await dbContext.Contracts.AsNoTracking()
            .Where(item => item.IsPublic || canViewPrivateArchives)
            .OrderByDescending(item => item.CreateTime).ToListAsync();
        model.Users = await userManager.Users.AsNoTracking().OrderBy(item => item.DisplayName).ToListAsync();
        model.CurrencyOptions = await currencyService.GetOptionsAsync();
    }

    private async Task PopulateEditPlanAsync(
        EditInvoicePlanViewModel model,
        SalesContract contract,
        ProjectNode? currentNode)
    {
        var nodes = await dbContext.ProjectNodes.AsNoTracking()
            .Where(node => node.ProjectId == contract.ProjectId &&
                node.Status != ProjectNodeStatus.Cancelled && node.Status != ProjectNodeStatus.Skipped)
            .OrderBy(node => node.Sequence).ThenBy(node => node.Id).ToListAsync();
        var otherUsedNodeIds = await dbContext.InvoicePlans.AsNoTracking()
            .Where(plan => plan.SalesContractId == contract.Id && plan.Id != model.PlanId && plan.ProjectNodeId.HasValue)
            .Select(plan => plan.ProjectNodeId!.Value).ToListAsync();
        var otherUsed = otherUsedNodeIds.ToHashSet();
        model.ProjectNodeOptions = nodes.Where(node => !otherUsed.Contains(node.Id)).ToList();
        model.HasEffectiveProjectNodes = nodes.Count > 0;
        model.CurrentNodeLabel = currentNode == null ? null : $"#{currentNode.Sequence} {currentNode.Name}";
        model.CurrentNodeRequiresCorrection =
            (nodes.Count > 0 && currentNode == null) ||
            (currentNode != null &&
             (!BillingService.IsEffectiveNodeStatus(currentNode.Status) ||
              currentNode.ProjectId != contract.ProjectId ||
              otherUsed.Contains(currentNode.Id)));
    }

    private async Task<int> CurrencyDecimalPlacesAsync(string currency) =>
        await dbContext.CurrencyDefinitions.AsNoTracking()
            .Where(item => item.Code == currency)
            .Select(item => (int?)item.DecimalPlaces)
            .SingleOrDefaultAsync() ?? 2;

    private string FirstModelError(string fallback) =>
        ModelState.Values.SelectMany(value => value.Errors)
            .Select(error => error.ErrorMessage)
            .FirstOrDefault(message => !string.IsNullOrWhiteSpace(message)) ?? fallback;

    private static bool CanReadApplicationSummary(
        InvoiceApplication application,
        string userId,
        AttachmentAccessContext access)
    {
        var hasHistory = application.ApprovalTasks.Any(task =>
            task.AssigneeUserId == userId || task.ActedById == userId);
        var financeCanRead = access.CanApproveInvoiceApplications && application.BusinessStatus is
            InvoiceApplicationBusinessStatus.FinanceReview or
            InvoiceApplicationBusinessStatus.Approved or
            InvoiceApplicationBusinessStatus.PartiallyIssued or
            InvoiceApplicationBusinessStatus.Issued;
        var issuerCanRead = access.CanIssueSalesInvoices && application.BusinessStatus is
            InvoiceApplicationBusinessStatus.Approved or
            InvoiceApplicationBusinessStatus.PartiallyIssued or
            InvoiceApplicationBusinessStatus.Issued;
        return application.ApplicantId == userId || hasHistory || financeCanRead || issuerCanRead;
    }

    private async Task<AttachmentAccessContext> AccessAsync() => new(
        CanViewAllProjects: await HasPermissionAsync(AppPermissionNames.CanViewAllProjects),
        CanAdministerProjects: await HasPermissionAsync(AppPermissionNames.CanAdministerProjects),
        CanManageSalesContracts: await HasPermissionAsync(AppPermissionNames.CanManageSalesContracts),
        CanApproveInvoiceApplications: await HasPermissionAsync(AppPermissionNames.CanApproveInvoiceApplications),
        CanIssueSalesInvoices: await HasPermissionAsync(AppPermissionNames.CanIssueSalesInvoices));
    private async Task<bool> HasPermissionAsync(string permission) => (await authorizationService.AuthorizeAsync(User, permission)).Succeeded;
    private string UploadUrl(string userId) => storageService.GetUploadUrl($"business-attachments/{userId}", true, 20, "pdf jpg jpeg png docx xlsx zip", true, userId);
    private IActionResult RedirectError(Guid id, string message) { TempData["BillingError"] = message; return RedirectToAction(nameof(Details), new { id }); }
}
