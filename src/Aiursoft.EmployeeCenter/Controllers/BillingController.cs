using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.BillingViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Billing;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class BillingController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    BillingService billingService,
    ApprovalInboxService approvalInboxService,
    AttachmentService attachmentService,
    StorageService storageService,
    Services.Currencies.CurrencyService currencyService) : Controller
{
    [HttpGet]
    [RenderInNavBar(NavGroupName = "Career", NavGroupOrder = 1, CascadedLinksGroupName = "Project Billing", CascadedLinksIcon = "file-text", CascadedLinksOrder = 5, LinkText = "My Invoice Applications", LinkOrder = 1)]
    [FinancePageTitle("Invoice Applications")]
    public async Task<IActionResult> InvoiceApplications()
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var applications = await dbContext.InvoiceApplications.AsNoTracking().Include(item => item.SalesContract).ThenInclude(contract => contract!.Project)
            .Where(item => item.ApplicantId == user.Id).OrderByDescending(item => item.CreationTime).ToListAsync();
        return this.StackView(new InvoiceApplicationIndexViewModel { Applications = applications }, "InvoiceApplications");
    }

    [HttpGet, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    [FinancePageTitle("Create Invoice Application")]
    public async Task<IActionResult> CreateApplication(Guid? contractId)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var model = new InvoiceApplicationEditorViewModel { SalesContractId = contractId ?? Guid.Empty };
        await PopulateApplicationEditorAsync(model, user);
        ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync();
        return this.StackView(model, "CreateApplication");
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    [FinancePageTitle("Create Invoice Application")]
    public async Task<IActionResult> CreateApplication(InvoiceApplicationEditorViewModel model)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        if (!ModelState.IsValid) { await PopulateApplicationEditorAsync(model, user); ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(); return this.StackView(model, "CreateApplication"); }
        try
        {
            var application = await billingService.CreateApplicationDraftAsync(model.SalesContractId, model.InvoicePlanId, model.RequestedAmount, model.RequestedInvoiceDate, model.Reason, user);
            return RedirectToAction(nameof(ApplicationDetails), new { id = application.Id });
        }
        catch (UnauthorizedAccessException) { return NotFound(); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException) { ModelState.AddModelError(string.Empty, ex.Message); await PopulateApplicationEditorAsync(model, user); ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(); return this.StackView(model, "CreateApplication"); }
    }

    [HttpGet, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    [FinancePageTitle("Edit Invoice Application")]
    public async Task<IActionResult> EditApplication(Guid id)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var application = await dbContext.InvoiceApplications.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id && item.ApplicantId == user.Id);
        if (application == null) return NotFound();
        if (application.BusinessStatus is not (InvoiceApplicationBusinessStatus.Draft or InvoiceApplicationBusinessStatus.Returned)) return BadRequest("Only draft or returned applications can be edited.");
        var model = new InvoiceApplicationEditorViewModel
        {
            Id = application.Id, Version = application.Version, SalesContractId = application.SalesContractId,
            InvoicePlanId = application.InvoicePlanId, RequestedAmount = application.RequestedAmount,
            RequestedInvoiceDate = application.RequestedInvoiceDate, Reason = application.Reason,
            PageTitle = "Edit Invoice Application"
        };
        await PopulateApplicationEditorAsync(model, user);
        ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(application.Currency);
        return this.StackView(model, "CreateApplication");
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    [FinancePageTitle("Edit Invoice Application")]
    public async Task<IActionResult> EditApplication(InvoiceApplicationEditorViewModel model)
    {
        if (!model.Id.HasValue) return BadRequest();
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        if (!ModelState.IsValid) { await PopulateApplicationEditorAsync(model, user); ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(); return this.StackView(model, "CreateApplication"); }
        try
        {
            await billingService.UpdateApplicationDraftAsync(model.Id.Value, model.Version, model.InvoicePlanId, model.RequestedAmount, model.RequestedInvoiceDate, model.Reason, user);
            return RedirectToAction(nameof(ApplicationDetails), new { id = model.Id.Value });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The application changed concurrently."); }
        catch (InvalidOperationException ex) { ModelState.AddModelError(string.Empty, ex.Message); await PopulateApplicationEditorAsync(model, user); ViewBag.CurrencyOptions = await currencyService.GetOptionsAsync(); return this.StackView(model, "CreateApplication"); }
    }

    [HttpGet]
    public async Task<IActionResult> ApplicationDetails(Guid id)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var canApprove = await HasPermissionAsync(AppPermissionNames.CanApproveInvoiceApplications);
        var canIssue = await HasPermissionAsync(AppPermissionNames.CanIssueSalesInvoices);
        var application = await dbContext.InvoiceApplications.AsNoTracking()
            .Include(item => item.Applicant).Include(item => item.SalesContract)!.ThenInclude(contract => contract!.Project)
            .Include(item => item.SalesContract)!.ThenInclude(contract => contract!.SellerCompanyEntity)
            .Include(item => item.SalesContract)!.ThenInclude(contract => contract!.Customer)
            .Include(item => item.InvoicePlan).Include(item => item.Lines).Include(item => item.ApprovalTasks).Include(item => item.SalesInvoices).ThenInclude(invoice => invoice.Receivable)
            .SingleOrDefaultAsync(item => item.Id == id);
        if (application == null) return NotFound();
        var currentTask = application.ApprovalTasks.Where(task => task.Status == InvoiceApprovalTaskStatus.Pending &&
                ((task.StepType == InvoiceApprovalStepType.ProjectManager && task.AssigneeUserId == user.Id) || (task.StepType == InvoiceApprovalStepType.Finance && canApprove)))
            .OrderBy(task => task.Sequence).FirstOrDefault();
        var hasHistory = application.ApprovalTasks.Any(task => task.AssigneeUserId == user.Id || task.ActedById == user.Id);
        var financeCanRead = canApprove && application.BusinessStatus is InvoiceApplicationBusinessStatus.FinanceReview or InvoiceApplicationBusinessStatus.Approved or InvoiceApplicationBusinessStatus.PartiallyIssued or InvoiceApplicationBusinessStatus.Issued;
        var issuerCanRead = canIssue && application.BusinessStatus is InvoiceApplicationBusinessStatus.Approved or InvoiceApplicationBusinessStatus.PartiallyIssued or InvoiceApplicationBusinessStatus.Issued;
        if (application.ApplicantId != user.Id && currentTask == null && !hasHistory && !financeCanRead && !issuerCanRead) return NotFound();
        var canSubmit = application.ApplicantId == user.Id && application.BusinessStatus is InvoiceApplicationBusinessStatus.Draft or InvoiceApplicationBusinessStatus.Returned;
        var links = await dbContext.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
            .Where(link => link.OwnerType == AttachmentOwnerType.InvoiceApplication && link.OwnerId == id.ToString() && link.RemovedAt == null).OrderBy(link => link.Category).ToListAsync();
        var issuedDocuments = await dbContext.InvoiceDocuments.AsNoTracking()
            .Include(document => document.PrimaryAttachment)
            .Include(document => document.ProcessingJob)
            .Where(document => document.InvoiceApplicationId == application.Id && document.Direction == InvoiceDirection.Output && !document.OperationallyRemovedAt.HasValue)
            .OrderByDescending(document => document.CreationTime)
            .ToListAsync();
        var issuedAttachmentIds = application.SalesInvoices.Where(invoice => invoice.IssuedInvoiceAttachmentId.HasValue)
            .Select(invoice => invoice.IssuedInvoiceAttachmentId!.Value).ToArray();
        var issuedInvoiceAttachments = await dbContext.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
            .Where(link => issuedAttachmentIds.Contains(link.AttachmentId) &&
                           link.OwnerType == AttachmentOwnerType.SalesInvoice &&
                           link.RemovedAt == null)
            .ToDictionaryAsync(link => link.AttachmentId);
        var currency = await dbContext.CurrencyDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Code == application.Currency)
            ?? throw new InvalidOperationException($"Currency {application.Currency} does not exist in Currency Management.");
        return this.StackView(new InvoiceApplicationDetailsViewModel
        {
            Application = application, CurrentTask = currentTask, Attachments = links, CanSubmit = canSubmit,
            CurrencyDecimalPlaces = currency.DecimalPlaces, CurrencySymbol = currency.Symbol,
            CanWithdraw = application.ApplicantId == user.Id && application.BusinessStatus is InvoiceApplicationBusinessStatus.ProjectApproval or InvoiceApplicationBusinessStatus.FinanceReview,
            CanApproveFinance = canApprove, CanIssue = canIssue,
            CanAcknowledgeIssuedInvoice = application.ApplicantId == user.Id && application.BusinessStatus == InvoiceApplicationBusinessStatus.Issued && !application.IssuedInvoiceAcknowledgedAt.HasValue,
            AttachmentUploadUrl = canSubmit ? UploadUrl(user.Id) : null,
            IssuedInvoiceUploadUrl = canIssue ? IssuedInvoiceUploadUrl(user.Id) : null,
            IssuedInvoiceDocuments = issuedDocuments,
            IssuedInvoiceAttachments = issuedInvoiceAttachments,
            PageTitle = application.ApplicationNo
        }, "ApplicationDetails");
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    public async Task<IActionResult> SubmitApplication(Guid id, long version)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { await billingService.SubmitApplicationAsync(id, version, user); return RedirectToAction(nameof(ApplicationDetails), new { id }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The contract balance changed concurrently."); }
        catch (InvalidOperationException ex) { return RedirectError(id, ex.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    public async Task<IActionResult> WithdrawApplication(Guid id)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { await billingService.WithdrawApplicationAsync(id, user); return RedirectToAction(nameof(ApplicationDetails), new { id }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The contract balance changed concurrently."); }
        catch (InvalidOperationException ex) { return RedirectError(id, ex.Message); }
    }

    [HttpGet]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Project Billing", CascadedLinksIcon = "file-text", CascadedLinksOrder = 3, LinkText = "Billing Approval Inbox", LinkOrder = 2)]
    [FinancePageTitle("Billing Approval Inbox")]
    public async Task<IActionResult> Inbox()
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var canApprove = await HasPermissionAsync(AppPermissionNames.CanApproveInvoiceApplications);
        var canIssue = await HasPermissionAsync(AppPermissionNames.CanIssueSalesInvoices);
        var tasks = await approvalInboxService.GetActionableBillingTasksAsync(user.Id, canApprove);
        var history = await approvalInboxService.GetBillingApprovalHistoryAsync(user.Id, canApprove);
        var issuable = canIssue ? await dbContext.InvoiceApplications.AsNoTracking().Include(item => item.SalesContract).Include(item => item.SalesInvoices)
            .Where(item => item.BusinessStatus == InvoiceApplicationBusinessStatus.Approved && !item.IssuedInvoiceBatchSubmittedAt.HasValue).OrderBy(item => item.ApprovedAt).ToListAsync() : [];
        return this.StackView(new BillingInboxViewModel { Tasks = tasks, History = history, IssuableApplications = issuable }, "Inbox");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Act(InvoiceApprovalActionViewModel model)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var canApproveFinance = await HasPermissionAsync(AppPermissionNames.CanApproveInvoiceApplications);
        if (!ModelState.IsValid)
            return await RedirectApprovalErrorAsync(
                model.TaskId,
                "Enter a valid billing approval action. Return and reject require a reason; permanent reject also requires confirmation.",
                user,
                canApproveFinance);
        try
        {
            await billingService.ActOnApplicationAsync(
                model.TaskId,
                model.Action,
                model.Comment,
                user,
                canApproveFinance,
                model.PermanentRejectConfirmed);
            return RedirectToAction(nameof(Inbox));
        }
        catch (Exception exception) when (exception is KeyNotFoundException or UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return await RedirectApprovalErrorAsync(
                model.TaskId,
                "The approval task or contract balance changed concurrently. Reload and review its current state.",
                user,
                canApproveFinance);
        }
        catch (InvalidOperationException exception)
        {
            return await RedirectApprovalErrorAsync(model.TaskId, exception.Message, user, canApproveFinance);
        }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    public async Task<IActionResult> AcknowledgeIssuedInvoice(Guid id)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await billingService.AcknowledgeIssuedInvoiceAsync(id, user, HttpContext.RequestAborted);
            TempData["BillingNotice"] = "Issued invoice result acknowledged.";
            return RedirectToAction(nameof(ApplicationDetails), new { id });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return NotFound(); }
        catch (InvalidOperationException exception) { return RedirectError(id, exception.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanIssueSalesInvoices)]
    public async Task<IActionResult> OperationallyRemoveIssuedInvoiceEvidence(Guid applicationId, Guid invoiceDocumentId)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await billingService.OperationallyRemoveIssuedInvoiceEvidenceAsync(applicationId, invoiceDocumentId, user, HttpContext.RequestAborted);
            TempData["BillingNotice"] = "OCR-rejected issued invoice evidence was removed from operational display; its immutable OCR and audit history was retained.";
            return RedirectToAction(nameof(ApplicationDetails), new { id = applicationId });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException exception) { return RedirectError(applicationId, exception.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanIssueSalesInvoices)]
    public async Task<IActionResult> QueueIssuedSalesInvoice(QueueIssuedSalesInvoiceViewModel model)
    {
        if (!ModelState.IsValid) return BadRequest("Upload one or more official issued invoice PDF or OFD files.");
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        if (model.Files.Any(file =>
                !string.Equals(Path.GetExtension(file.StoragePath), Path.GetExtension(file.OriginalFileName), StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(file.OriginalFileName) is not (".pdf" or ".ofd")))
            return BadRequest("Every issued sales invoice must be a PDF or OFD file.");
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, HttpContext.RequestAborted)
            : null;
        try
        {
            var attachmentIds = new List<Guid>();
            foreach (var file in model.Files)
            {
                var attachment = await attachmentService.RegisterExistingAsync(
                    file.StoragePath,
                    AttachmentStorageArea.Vault,
                    file.OriginalFileName,
                    "application/octet-stream",
                    user,
                    HttpContext.RequestAborted);
                attachmentIds.Add(attachment.Id);
            }
            await billingService.QueueIssuedSalesInvoiceBatchForRecognitionAsync(
                model.ApplicationId,
                attachmentIds,
                user,
                HttpContext.RequestAborted);
            if (transaction != null) await transaction.CommitAsync(HttpContext.RequestAborted);
            TempData["BillingNotice"] = "Issued sales invoice batch uploaded and queued for automatic recognition.";
            return RedirectToAction(nameof(ApplicationDetails), new { id = model.ApplicationId });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The invoice application or contract balance changed concurrently."); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException or FileNotFoundException or DbUpdateException)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet, Authorize(Policy = AppPermissionNames.CanViewReceivables)]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Project Billing", CascadedLinksIcon = "file-text", CascadedLinksOrder = 3, LinkText = "Receivables", LinkOrder = 3)]
    [FinancePageTitle("Receivables")]
    public async Task<IActionResult> Receivables()
    {
        var receivables = await dbContext.Receivables.AsNoTracking().Include(item => item.SalesInvoice).Include(item => item.Project).Include(item => item.Customer)
            .OrderBy(item => item.Status).ThenBy(item => item.DueDate).ToListAsync();
        return this.StackView(new ReceivableIndexViewModel { Receivables = receivables }, "Receivables");
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitInvoiceApplications)]
    public async Task<IActionResult> AddAttachment(Guid id, string storagePath, AttachmentCategory category)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync() : null;
        try
        {
            var attachment = await attachmentService.RegisterExistingAsync(storagePath, AttachmentStorageArea.Vault, Path.GetFileName(storagePath.Replace('\\', '/')), "application/octet-stream", user);
            await attachmentService.LinkAsync(attachment.Id, AttachmentOwnerType.InvoiceApplication, id.ToString(), category, user, await AccessAsync());
            if (transaction != null) await transaction.CommitAsync();
            return RedirectToAction(nameof(ApplicationDetails), new { id });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException or FileNotFoundException or DbUpdateException) { return RedirectError(id, ex.Message); }
    }

    [HttpGet]
    public async Task<IActionResult> Attachment(Guid id, Guid attachmentId)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { return Redirect(await attachmentService.GetAuthorizedDownloadUrlAsync(attachmentId, AttachmentOwnerType.InvoiceApplication, id.ToString(), user, await AccessAsync())); }
        catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException) { return NotFound(); }
    }

    [HttpGet]
    public async Task<IActionResult> SalesInvoiceAttachment(Guid id, Guid attachmentId)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            return Redirect(await attachmentService.GetAuthorizedDownloadUrlAsync(
                attachmentId,
                AttachmentOwnerType.SalesInvoice,
                id.ToString(),
                user,
                await AccessAsync()));
        }
        catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException) { return NotFound(); }
    }

    private async Task<IActionResult> RedirectApprovalErrorAsync(
        long taskId,
        string message,
        User user,
        bool canApproveFinance)
    {
        if (taskId <= 0) return NotFound();
        var applicationId = await approvalInboxService.GetAuthorizedApplicationIdForTaskAsync(
            taskId,
            user.Id,
            canApproveFinance);
        if (!applicationId.HasValue) return NotFound();
        TempData["BillingError"] = message;
        return RedirectToAction(nameof(ApplicationDetails), new { id = applicationId.Value });
    }

    private async Task PopulateApplicationEditorAsync(InvoiceApplicationEditorViewModel model, User user)
    {
        model.Contracts = await AccessibleContractsAsync(user);
        if (model.SalesContractId == Guid.Empty ||
            (!model.Id.HasValue && model.Contracts.All(contract => contract.Id != model.SalesContractId)))
        {
            model.SalesContractId = model.Contracts.FirstOrDefault()?.Id ?? Guid.Empty;
        }
        var planOptions = model.Contracts.SelectMany(contract => contract.InvoicePlans
            .Select((plan, index) => ToPlanOption(contract, plan, index + 1, false))).ToList();
        if (model.InvoicePlanId.HasValue && model.Id.HasValue &&
            planOptions.All(option => option.PlanId != model.InvoicePlanId.Value))
        {
            var historicalPlan = await dbContext.InvoicePlans.AsNoTracking()
                .Include(plan => plan.ProjectNode)
                .SingleOrDefaultAsync(plan => plan.Id == model.InvoicePlanId.Value &&
                    plan.SalesContractId == model.SalesContractId &&
                    plan.InvoiceApplications.Any(application => application.Id == model.Id.Value && application.ApplicantId == user.Id));
            var contract = model.Contracts.SingleOrDefault(item => item.Id == model.SalesContractId);
            if (historicalPlan != null)
            {
                contract ??= await dbContext.SalesContracts.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.Id == model.SalesContractId);
                if (contract != null)
                {
                    planOptions.Add(ToPlanOption(contract, historicalPlan,
                        planOptions.Count(option => option.ContractId == contract.Id) + 1, true));
                }
            }
        }
        model.PlanOptions = planOptions;
    }

    private static InvoicePlanOptionViewModel ToPlanOption(
        SalesContract contract,
        InvoicePlan plan,
        int displayOrder,
        bool isHistoricalCurrent) => new()
    {
        ContractId = contract.Id,
        PlanId = plan.Id,
        DisplayOrder = displayOrder,
        StageName = plan.StageName,
        ProjectNodeName = plan.ProjectNode?.Name,
        ProjectNodeSequence = plan.ProjectNode?.Sequence,
        Currency = contract.Currency,
        PlannedAmount = plan.PlannedAmount,
        PlannedInvoiceDate = plan.PlannedInvoiceDate,
        Sequence = plan.Sequence,
        IsHistoricalCurrent = isHistoricalCurrent
    };

    private async Task<List<SalesContract>> AccessibleContractsAsync(User user)
    {
        var contracts = await dbContext.SalesContracts.AsNoTracking()
            .Include(item => item.Project)
            .Include(item => item.InvoicePlans.Where(plan => plan.Status != InvoicePlanStatus.Cancelled))
                .ThenInclude(plan => plan.ProjectNode)
            .Where(item => item.Status == SalesContractStatus.Active &&
                (item.OwnerId == user.Id || item.Project!.CreatedById == user.Id || item.Project.ManagerId == user.Id ||
                 item.Project.Members.Any(member => member.UserId == user.Id && member.IsActive)))
            .OrderBy(item => item.ContractNo)
            .ToListAsync();
        foreach (var contract in contracts)
        {
            var orderedPlans = contract.InvoicePlans.OrderByBusinessDisplay().ToList();
            contract.InvoicePlans.Clear();
            foreach (var plan in orderedPlans) contract.InvoicePlans.Add(plan);
        }
        return contracts;
    }

    private async Task<bool> HasPermissionAsync(string permission) => (await authorizationService.AuthorizeAsync(User, permission)).Succeeded;
    private async Task<AttachmentAccessContext> AccessAsync() => new(
        CanViewAllProjects: await HasPermissionAsync(AppPermissionNames.CanViewAllProjects), CanAdministerProjects: await HasPermissionAsync(AppPermissionNames.CanAdministerProjects),
        CanManageSalesContracts: await HasPermissionAsync(AppPermissionNames.CanManageSalesContracts), CanApproveInvoiceApplications: await HasPermissionAsync(AppPermissionNames.CanApproveInvoiceApplications),
        CanIssueSalesInvoices: await HasPermissionAsync(AppPermissionNames.CanIssueSalesInvoices));
    private string UploadUrl(string userId) => storageService.GetUploadUrl($"business-attachments/{userId}", true, 20, "pdf jpg jpeg png docx xlsx zip", true, userId);
    private string IssuedInvoiceUploadUrl(string userId) => storageService.GetExpenseEvidenceUploadUrl($"business-attachments/{userId}", true, 20, userId);
    private IActionResult RedirectError(Guid id, string message) { TempData["BillingError"] = message; return RedirectToAction(nameof(ApplicationDetails), new { id }); }
}
