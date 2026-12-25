using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ExpenseClaimViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class ExpenseClaimsController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    ExpenseClaimService claimService,
    ExpenseNoInvoiceService noInvoiceService,
    AttachmentService attachmentService,
    StorageService storageService,
    CurrencyService currencyService,
    [FromServices] ApprovalCountService approvalCountService,
    FinanceUiLocalizer financeUiLocalizer) : Controller
{
    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Expense Claims",
        CascadedLinksIcon = "receipt",
        CascadedLinksOrder = 6,
        LinkText = "My Expense Claims",
        LinkOrder = 1)]
    [FinancePageTitle("My Expense Claims")]
    public async Task<IActionResult> Index()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var claims = await dbContext.ExpenseClaims.AsNoTracking()
            .Where(claim => claim.SubmitterId == user.Id)
            .Include(claim => claim.Items.Where(item => !item.IsDeleted))
            .OrderByDescending(claim => claim.CreationTime)
            .ToListAsync();
        return this.StackView(new ExpenseClaimIndexViewModel { Claims = claims });
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    [FinancePageTitle("Create Expense Claim")]
    public async Task<IActionResult> Create()
    {
        var model = new ExpenseClaimEditorViewModel();
        await PopulateEditorAsync(model);
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    [FinancePageTitle("Create Expense Claim")]
    public async Task<IActionResult> Create(ExpenseClaimEditorViewModel model)
    {
        if (!ModelState.IsValid)
        {
            await PopulateEditorAsync(model);
            return this.StackView(model);
        }
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            var claim = await claimService.CreateDraftAsync(
                model.Title,
                model.Purpose,
                model.Currency,
                model.CompanyEntityId,
                user);
            return RedirectToAction(nameof(Details), new { id = claim.Id });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await PopulateEditorAsync(model);
            return this.StackView(model);
        }
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    [FinancePageTitle("Edit Expense Claim Draft")]
    public async Task<IActionResult> Edit(Guid id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var claim = await dbContext.ExpenseClaims.AsNoTracking().SingleOrDefaultAsync(item =>
            item.Id == id && item.SubmitterId == user.Id);
        if (claim == null) return NotFound();
        if (claim.BusinessStatus is not (ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn))
        {
            return BadRequest("Only draft, returned, or withdrawn claims can be edited.");
        }
        var model = new ExpenseClaimEditorViewModel
        {
            Id = claim.Id,
            Version = claim.Version,
            Title = claim.Title,
            Purpose = claim.Purpose,
            Currency = claim.ClaimCurrency,
            CompanyEntityId = claim.CompanyEntityId,
            PageTitle = "Edit Expense Claim Draft"
        };
        await PopulateEditorAsync(model);
        return this.StackView(model, "Create");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    [FinancePageTitle("Edit Expense Claim Draft")]
    public async Task<IActionResult> Edit(ExpenseClaimEditorViewModel model)
    {
        if (!model.Id.HasValue) return BadRequest();
        if (!ModelState.IsValid)
        {
            await PopulateEditorAsync(model);
            return this.StackView(model, "Create");
        }
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await claimService.UpdateDraftAsync(
                model.Id.Value,
                model.Version,
                model.Title,
                model.Purpose,
                model.Currency,
                model.CompanyEntityId,
                user);
            return RedirectToAction(nameof(Details), new { id = model.Id.Value });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The expense claim changed concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await PopulateEditorAsync(model);
            return this.StackView(model, "Create");
        }
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canApproveFinance = await HasPermissionAsync(AppPermissionNames.CanApproveReimbursement);
        var canExecutePayment = await HasPermissionAsync(AppPermissionNames.CanExecutePayments);
        var claim = await dbContext.ExpenseClaims.AsNoTracking()
            .Include(item => item.Submitter)
            .Include(item => item.CompanyEntity)
            .Include(item => item.Items).ThenInclude(item => item.TransportDetail)
            .Include(item => item.Items).ThenInclude(item => item.LodgingDetail)
            .Include(item => item.Items).ThenInclude(item => item.MealDetail)
            .Include(item => item.Items).ThenInclude(item => item.PrivateCarDetail)
            .Include(item => item.Items).ThenInclude(item => item.FuelDetail)
            .Include(item => item.Items).ThenInclude(item => item.TollDetail)
            .Include(item => item.Items).ThenInclude(item => item.ParkingDetail)
            .Include(item => item.Items).ThenInclude(item => item.RideHailingDetail)
            .Include(item => item.Items).ThenInclude(item => item.NoInvoiceException)
            .Include(item => item.Items).ThenInclude(item => item.DetailValues).ThenInclude(value => value.Definition)
            .Include(item => item.Items).ThenInclude(item => item.CostObject)!.ThenInclude(costObject => costObject!.Project)
            .Include(item => item.Items).ThenInclude(item => item.CostAllocations).ThenInclude(allocation => allocation.CostObject)!.ThenInclude(costObject => costObject!.Project)
            .Include(item => item.ApprovalTasks).ThenInclude(task => task.Project)
            .Include(item => item.StatusHistory)
            .SingleOrDefaultAsync(item => item.Id == id);
        if (claim == null) return NotFound();
        var actionableTaskIds = await approvalCountService.GetActionableExpenseTasks(user.Id, canApproveFinance)
            .Where(task => task.ExpenseClaimId == id).Select(task => task.Id).ToListAsync();
        var currentTask = claim.ApprovalTasks.Where(task => actionableTaskIds.Contains(task.Id))
            .OrderBy(task => task.Sequence).ThenBy(task => task.ProjectId).FirstOrDefault();
        var hasApprovalHistory = claim.ApprovalTasks.Any(task => task.AssigneeUserId == user.Id);
        var hasFinanceHistory = claim.ApprovalTasks.Any(task =>
            task.StepType == ExpenseApprovalStepType.Finance && task.ActedById == user.Id);
        var financeCanRead = hasFinanceHistory ||
            (canApproveFinance && claim.BusinessStatus is
                ExpenseClaimBusinessStatus.FinanceReview or
                ExpenseClaimBusinessStatus.PaymentPending or
                ExpenseClaimBusinessStatus.Paid);
        var paymentCanRead = canExecutePayment && claim.BusinessStatus is
            ExpenseClaimBusinessStatus.PaymentPending or ExpenseClaimBusinessStatus.Paid;
        var canRead = claim.SubmitterId == user.Id || currentTask != null || hasApprovalHistory || financeCanRead || paymentCanRead;
        if (!canRead) return NotFound();
        var canEdit = claim.SubmitterId == user.Id &&
                      claim.BusinessStatus is ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn;
        var costObjects = canEdit ? await AccessibleCostObjectsAsync(user) : [];
        var links = await dbContext.AttachmentLinks.AsNoTracking()
            .Include(link => link.Attachment)
            .Where(link => link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                           link.OwnerId == claim.Id.ToString() &&
                           link.RemovedAt == null)
            .OrderBy(link => link.Category)
            .ThenBy(link => link.CreatedAt)
            .ToListAsync();

        var documents = await dbContext.InvoiceDocuments.AsNoTracking().Include(document => document.ProcessingJob)
            .Include(document => document.Allocations.Where(allocation => allocation.Status == InvoiceAllocationStatus.Active))
            .Where(document => document.ExpenseClaimId == claim.Id).ToDictionaryAsync(document => document.PrimaryAttachmentId);
        var evidenceLinks = await dbContext.ExpenseItemEvidenceLinks.AsNoTracking()
            .Where(link => link.ExpenseItem!.ExpenseClaimId == claim.Id && !link.ExpenseItem.IsDeleted && link.RemovedAt == null)
            .ToListAsync();
        var evidenceByItem = claim.Items.Where(item => !item.IsDeleted).ToDictionary(item => item.Id, item =>
            (IReadOnlyList<ExpenseEvidenceFile>)links.Select(link =>
            {
                var invoice = link.Category == AttachmentCategory.Invoice ? documents.GetValueOrDefault(link.AttachmentId) : null;
                var evidence = evidenceLinks.FirstOrDefault(value => value.ExpenseItemId == item.Id && value.AttachmentLinkId == link.Id);
                // New documents are directly owned by one item. Allocation rows remain visible only for historical documents.
                var allocation = invoice?.ExpenseItemId == null
                    ? invoice?.Allocations.FirstOrDefault(value => value.ExpenseItemId == item.Id)
                    : null;
                return new ExpenseEvidenceFile(link, invoice, evidence?.Id, allocation);
            }).Where(file => file.EvidenceId.HasValue || file.Allocation != null || file.Invoice?.ExpenseItemId == item.Id).ToArray());
        var usedLinkIds = evidenceByItem.Values.SelectMany(files => files).Select(file => file.ClaimLink.Id).ToHashSet();
        var invoiceCompliance = await ExpenseInvoiceCompliance.EvaluateAsync(dbContext, claim.Id);
        return this.StackView(new ExpenseClaimDetailsViewModel
        {
            Claim = claim,
            InvoiceCompliance = invoiceCompliance,
            InvoiceValidationIssues = await dbContext.ExpenseInvoiceValidationIssues.AsNoTracking()
                .Where(issue => issue.ExpenseClaimId == claim.Id)
                .OrderBy(issue => issue.ExpenseItemId).ThenBy(issue => issue.DetectedAt).ThenBy(issue => issue.Id)
                .ToListAsync(),
            CurrencyOptions = canEdit ? await currencyService.GetOptionsAsync(claim.ClaimCurrency) : [],
            CostObjects = costObjects,
            Users = canEdit ? await userManager.Users.AsNoTracking().OrderBy(user => user.DisplayName).ToListAsync() : [],
            Attachments = links,
            EvidenceByItem = evidenceByItem,
            CommonAttachments = links.Where(link => !usedLinkIds.Contains(link.Id) &&
                !(link.Category == AttachmentCategory.General && links.Any(other => other.AttachmentId == link.AttachmentId && other.Category == AttachmentCategory.Invoice))).ToArray(),
            InvoiceDocumentsByAttachment = documents,
            PurchaseDefinitions = canEdit && claim.CompanyEntityId.HasValue
                ? await dbContext.ExpenseDetailDefinitions.AsNoTracking().Where(definition =>
                    definition.CompanyEntityId == claim.CompanyEntityId &&
                    definition.CategoryCode == ExpenseCategoryCodes.ProjectPurchase)
                    .OrderBy(definition => definition.DisplayName).ToListAsync()
                : [],
            StandardEvaluations = await dbContext.ExpenseStandardEvaluations.AsNoTracking()
                .Where(evaluation => evaluation.ExpenseClaimId == claim.Id && !evaluation.ExpenseItem!.IsDeleted)
                .OrderByDescending(evaluation => evaluation.EvaluatedAt).ToListAsync(),
            AttachmentUploadUrl = canEdit
                ? storageService.GetExpenseEvidenceUploadUrl(
                    $"business-attachments/{user.Id}",
                    isVault: true,
                    maxSizeInMb: 20,
                    subjectUserId: user.Id)
                : null,
            CanEdit = canEdit,
            CanWithdraw = claim.SubmitterId == user.Id && claim.BusinessStatus is ExpenseClaimBusinessStatus.InvoiceRecognition or ExpenseClaimBusinessStatus.ProjectApproval or ExpenseClaimBusinessStatus.FinanceReview,
            CanApproveFinance = canApproveFinance,
            Payment = await dbContext.Payments.AsNoTracking().SingleOrDefaultAsync(payment => payment.ExpenseClaimId == claim.Id),
            CurrentTask = currentTask,
            PageTitle = claim.ClaimNo
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> AddItem(Guid id, AddExpenseItemViewModel model)
    {
        foreach (var (field, message) in new[]
        {
            (nameof(model.TransportOrigin), "Transport origin is required and limited to 200 characters."),
            (nameof(model.TransportDestination), "Transport destination is required and limited to 200 characters."),
            (nameof(model.TransportMode), "Select a valid transport mode.")
        })
        {
            if (model.CategoryCode != ExpenseCategoryCodes.Transport) ModelState.Remove(field);
            else if (ModelState[field]?.Errors.Count > 0) return RedirectWithError(id, message);
        }
        if (!ModelState.IsValid) return RedirectWithError(id, "Enter valid expense item information.");
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            var details = new ExpenseItemDetailsInput(
                Lodging: model.CategoryCode == ExpenseCategoryCodes.Lodging && model.CheckInDate.HasValue && model.CheckOutDate.HasValue
                    ? new ExpenseLodgingInput(model.CheckInDate.Value, model.CheckOutDate.Value, model.City ?? string.Empty, model.HotelName ?? string.Empty, model.LodgingCityCode) : null,
                Meal: model.CategoryCode == ExpenseCategoryCodes.Meal
                    ? new ExpenseMealInput(model.MealType ?? string.Empty, model.AttendeeCount ?? 0, model.BusinessPurpose, model.DiningLocation) : null,
                PrivateCar: model.CategoryCode == ExpenseCategoryCodes.PrivateCar
                    ? new ExpensePrivateCarInput(model.PrivateCarOrigin ?? string.Empty, model.PrivateCarDestination ?? string.Empty, model.PrivateCarDistanceKm ?? 0, model.RatePerKm ?? 0, model.VehiclePlate) : null,
                RideHailing: model.CategoryCode == ExpenseCategoryCodes.RideHailing
                    ? new ExpenseRideHailingInput(model.PickupLocation ?? string.Empty, model.DropoffLocation ?? string.Empty) : null,
                DynamicFields: model.CategoryCode == ExpenseCategoryCodes.ProjectPurchase
                    ? model.DynamicFields.Select(value => new ExpenseDynamicFieldInput(value.DefinitionId, value.Value)).ToList()
                    : [],
                Fuel: model.CategoryCode == ExpenseCategoryCodes.Fuel
                    ? new ExpenseFuelInput(model.FuelOrigin ?? string.Empty, model.FuelDestination ?? string.Empty, model.FuelDistanceKm ?? 0) : null,
                Toll: model.CategoryCode == ExpenseCategoryCodes.Toll
                    ? new ExpenseTollInput(model.TollOrigin ?? string.Empty, model.TollDestination ?? string.Empty) : null,
                Parking: model.CategoryCode == ExpenseCategoryCodes.Parking
                    ? new ExpenseParkingInput(model.ParkingLocation ?? string.Empty, model.ParkingStartedAt, model.ParkingEndedAt) : null,
                Transport: model.CategoryCode == ExpenseCategoryCodes.Transport
                    ? new ExpenseTransportInput(model.TransportOrigin ?? string.Empty, model.TransportDestination ?? string.Empty, model.TransportMode ?? 0) : null);
            var item = await claimService.AddItemAndReturnAsync(
                id, model.ExpenseDate, model.CategoryCode, model.Description, model.Merchant,
                model.OriginalAmount, model.OriginalCurrency, model.ExchangeRate, model.ReimbursableAmount,
                model.PaymentSource, model.CostObjectId, user, details);
            return RedirectToAction(nameof(Details), "ExpenseClaims", new { id, newItem = item.Id }, $"expense-item-{item.Id}");
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return RedirectWithError(id, ex.Message);
        }
        catch (DbUpdateException)
        {
            return Conflict("The expense item sequence changed concurrently. Reload and try again.");
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> DeleteItem(Guid id, long itemId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await claimService.DeleteItemAsync(id, itemId, user);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The expense item changed concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            return RedirectWithError(id, ex.Message);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> ChangeProject(Guid id, ExpenseItemProjectOwnershipViewModel model)
    {
        if (!ModelState.IsValid) return RedirectWithError(id, "Select one owning project for this expense item.", model.ItemId);
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await claimService.UpdateItemCostObjectAsync(id, model.ItemId, model.CostObjectId, model.ItemVersion, user);
            return RedirectToAction(nameof(Details), "ExpenseClaims", new { id }, $"expense-item-{model.ItemId}");
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The expense item changed concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            return RedirectWithError(id, ex.Message, model.ItemId);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public IActionResult AddAllocation(Guid id) => ExpenseAllocationGone();

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public IActionResult DeleteAllocation(Guid id) => ExpenseAllocationGone();

    private ContentResult ExpenseAllocationGone() => new()
    {
        StatusCode = StatusCodes.Status410Gone,
        ContentType = "text/plain; charset=utf-8",
        Content = financeUiLocalizer.Text("Expense items use one owning project. Project allocation changes are no longer available.")
    };

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> RequestNoInvoice(Guid id, NoInvoiceRequestViewModel model)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await noInvoiceService.RequestAsync(id, model.ExpenseItemId, model.ReasonCode, model.Explanation, user);
        }
        catch (InvalidOperationException) { }
        return NoInvoicePolicyGone();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanApproveReimbursement)]
    public async Task<IActionResult> ReviewNoInvoice([FromRoute] Guid id, [FromForm] NoInvoiceReviewViewModel model)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await noInvoiceService.ReviewAsync(id, model.ExceptionId, model.Version, model.Action, model.Comment, user, true);
        }
        catch (InvalidOperationException) { }
        return NoInvoicePolicyGone();
    }

    private ContentResult NoInvoicePolicyGone() => new()
    {
        StatusCode = StatusCodes.Status410Gone,
        ContentType = "text/plain; charset=utf-8",
        Content = financeUiLocalizer.Text(ExpenseInvoiceCompliance.DisabledMessage)
    };

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> RegisterEvidence([FromRoute] Guid id, [FromBody] RegisterExpenseEvidenceViewModel model,
        [FromServices] ExpenseItemEvidenceService evidence)
    {
        if (!ModelState.IsValid) return BadRequest(new { error = financeUiLocalizer.Text(ExpenseItemEvidenceService.InvalidUpload) });
        var actor = await userManager.GetUserAsync(User); if (actor == null) return Unauthorized();
        try
        {
            var link = await evidence.RegisterAsync(id, model.ExpenseItemId, model.StoragePath, model.OriginalFileName, model.Category, actor);
            var attachmentId = await dbContext.AttachmentLinks.Where(value => value.Id == link.AttachmentLinkId).Select(value => value.AttachmentId).SingleAsync();
            var documentId = await dbContext.InvoiceDocuments.Where(value => value.PrimaryAttachmentId == attachmentId && value.ExpenseClaimId == id).Select(value => (Guid?)value.Id).SingleOrDefaultAsync();
            var claimVersion = await dbContext.ExpenseClaims.Where(claim => claim.Id == id).Select(claim => claim.Version).SingleAsync();
            return Json(new { evidenceId = link.Id, claimLinkId = link.AttachmentLinkId, attachmentId, documentId, claimVersion,
                downloadUrl = Url.Action(nameof(AttachmentDownloadUrl), new { id, attachmentId }),
                invoiceUrl = documentId.HasValue ? Url.Action("Details", "InvoiceDocuments", new { id = documentId.Value, targetItemId = model.ExpenseItemId }) : null });
        }
        catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException) { return NotFound(new { error = financeUiLocalizer.Text(ExpenseItemEvidenceService.InvalidEvidence) }); }
        catch (DbUpdateException) { return Conflict(new { error = financeUiLocalizer.Text(ExpenseItemEvidenceService.RetryConflict) }); }
        catch (InvalidOperationException ex) when (ex.Message == ExpenseEvidenceFilePolicy.InvalidFormat || ex.Message == ExpenseEvidenceFilePolicy.InvalidSize)
        {
            return BadRequest(new
            {
                code = ex.Message == ExpenseEvidenceFilePolicy.InvalidFormat ? "invalidFormat" : "invalidSize",
                error = EvidenceFileError(model.OriginalFileName, model.Category, ex.Message)
            });
        }
        catch (InvalidOperationException ex) when (ex.Message is ExpenseItemEvidenceService.InvoiceAlreadyOwned or
                                                   InvoiceDocumentService.SingleItemOwnershipMessage or
                                                   InvoiceDocumentService.ActiveInvoiceDuplicateMessage)
        {
            return BadRequest(new
            {
                code = "invoiceAlreadyInUse",
                error = financeUiLocalizer.Text("This invoice is still assigned to another active expense item. Unlink it there before retrying.")
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        { return BadRequest(new { error = financeUiLocalizer.Text(ExpenseItemEvidenceService.InvalidUpload) }); }
    }

    private string EvidenceFileError(string name, AttachmentCategory category, string message)
    {
        if (message != ExpenseEvidenceFilePolicy.InvalidFormat)
            return financeUiLocalizer.Format(ExpenseEvidenceFilePolicy.FileErrorTemplate, name, financeUiLocalizer.Text(message));
        var extension = Path.GetExtension(name);
        var formats = category == AttachmentCategory.Invoice ? ExpenseEvidenceFilePolicy.InvoiceExtensions : ExpenseEvidenceFilePolicy.SupportingExtensions;
        return financeUiLocalizer.Format(ExpenseEvidenceFilePolicy.FormatErrorTemplate, name,
            string.IsNullOrEmpty(extension) ? financeUiLocalizer.Text("No extension") : extension,
            financeUiLocalizer.Text(category == AttachmentCategory.Requirement ? "requirement" : category.ToString()),
            string.Join(", ", formats.Select(format => format[1..].ToUpperInvariant())));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public Task<IActionResult> LinkEvidence([FromRoute] Guid id, [FromForm] LinkExpenseEvidenceViewModel model,
        [FromServices] ExpenseItemEvidenceService evidence) => EvidenceActionAsync(id, model.ExpenseItemId,
            actor => evidence.LinkExistingAsync(id, model.ExpenseItemId, model.ClaimLinkIds, model.UseAsInvoice, actor));

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public Task<IActionResult> UnlinkEvidence([FromRoute] Guid id, [FromForm] long expenseItemId, [FromForm] long claimLinkId,
        [FromServices] ExpenseItemEvidenceService evidence) => EvidenceActionAsync(id, expenseItemId,
            actor => evidence.UnlinkAsync(id, expenseItemId, claimLinkId, actor));

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public IActionResult RemoveCommonEvidence([FromRoute] Guid id, [FromForm] long claimLinkId) => ItemEvidenceOnlyGone();

    private ContentResult ItemEvidenceOnlyGone() => new()
    {
        StatusCode = StatusCodes.Status410Gone,
        ContentType = "text/plain; charset=utf-8",
        Content = financeUiLocalizer.Text("Claim-level attachment changes are no longer available. Add or manage files from the relevant expense item.")
    };

    private async Task<IActionResult> EvidenceActionAsync(Guid id, long? itemId, Func<User, Task> action)
    {
        var actor = await userManager.GetUserAsync(User); if (actor == null) return Unauthorized();
        if (!ModelState.IsValid) return RedirectWithError(id, ExpenseItemEvidenceService.InvalidEvidence, itemId);
        try { await action(actor); }
        catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException) { return NotFound(); }
        catch (DbUpdateException) { return RedirectWithError(id, ExpenseItemEvidenceService.RetryConflict, itemId); }
        catch (InvalidOperationException ex) { return RedirectWithError(id, ex.Message, itemId); }
        catch (Exception ex) when (ex is ArgumentException or IOException) { return RedirectWithError(id, ExpenseItemEvidenceService.InvalidUpload, itemId); }
        return RedirectToAction(nameof(Details), "ExpenseClaims", new { id }, itemId.HasValue ? $"expense-item-{itemId}" : "common-evidence");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public IActionResult AddAttachment([FromRoute] Guid id, [FromForm] AddExpenseAttachmentViewModel model) => ItemEvidenceOnlyGone();

    [HttpGet]
    public async Task<IActionResult> AttachmentDownloadUrl(Guid id, Guid attachmentId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            var url = await attachmentService.GetAuthorizedDownloadUrlAsync(
                attachmentId,
                AttachmentOwnerType.ExpenseClaim,
                id.ToString(),
                user,
                await AttachmentAccessAsync());
            return Redirect(url);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Submit(Guid id, long version)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await claimService.SubmitAsync(id, version, user);
            TempData["ExpenseClaimNotice"] = "Expense claim submitted successfully and is awaiting automatic invoice recognition.";
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The expense claim changed concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            return RedirectWithError(id, ex.Message);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Withdraw(Guid id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await claimService.WithdrawAsync(id, user);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The expense claim changed concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            return RedirectWithError(id, ex.Message);
        }
    }

    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Expense Claims",
        CascadedLinksIcon = "receipt",
        CascadedLinksOrder = 6,
        LinkText = "Expense Approval Inbox",
        LinkOrder = 2)]
    [FinancePageTitle("Expense Approval Inbox")]
    public async Task<IActionResult> Inbox()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canApproveFinance = await HasPermissionAsync(AppPermissionNames.CanApproveReimbursement);
        var tasks = await approvalCountService.GetActionableExpenseTasksAsync(user.Id, canApproveFinance);
        var history = await approvalCountService.GetExpenseApprovalHistoryAsync(user.Id, canApproveFinance);
        return this.StackView(new ExpenseApprovalInboxViewModel { Tasks = tasks, History = history });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Act(ExpenseApprovalActionViewModel model)
    {
        if (!ModelState.IsValid) return BadRequest("Enter a valid action and comment.");
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await claimService.ActOnTaskAsync(
                model.TaskId,
                model.Action,
                model.Comment,
                user,
                await HasPermissionAsync(AppPermissionNames.CanApproveReimbursement),
                model.ApprovedTotal);
            return RedirectToAction(nameof(Inbox));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The approval task, project budget, or document number changed concurrently. Reload and try again.");
        }
        catch (DbUpdateException ex)
        {
            return Conflict(ex.InnerException?.Message ?? ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(financeUiLocalizer.Text(ex.Message));
        }
    }


    private async Task PopulateEditorAsync(ExpenseClaimEditorViewModel model)
    {
        model.CompanyEntities = await dbContext.CompanyEntities.AsNoTracking()
            .Where(entity => entity.IsActive && entity.CanOwnProjects)
            .OrderBy(entity => entity.CompanyName)
            .ToListAsync();
        model.CurrencyOptions = await currencyService.GetOptionsAsync(model.Id.HasValue ? model.Currency : null);
    }

    private async Task<List<CostObject>> AccessibleCostObjectsAsync(User user)
    {
        return await dbContext.CostObjects.AsNoTracking()
            .Include(item => item.Project)!.ThenInclude(project => project!.Customer)
            .Where(item => item.IsActive && item.Project != null && item.Project.Status == ProjectStatus.Active &&
                           (item.Project.CreatedById == user.Id || item.Project.ManagerId == user.Id ||
                            item.Project.Members.Any(member => member.UserId == user.Id && member.IsActive)))
            .OrderBy(item => item.Code)
            .ToListAsync();
    }

    private async Task<bool> HasPermissionAsync(string permission) =>
        (await authorizationService.AuthorizeAsync(User, permission)).Succeeded;


    private async Task<AttachmentAccessContext> AttachmentAccessAsync() => new(
        CanViewAllProjects: await HasPermissionAsync(AppPermissionNames.CanViewAllProjects),
        CanAdministerProjects: await HasPermissionAsync(AppPermissionNames.CanAdministerProjects),
        CanManageCustomers: await HasPermissionAsync(AppPermissionNames.CanManageCustomers),
        CanApproveRequirements: await HasPermissionAsync(AppPermissionNames.CanApproveProjectRequirements),
        CanApproveExpenseClaims: await HasPermissionAsync(AppPermissionNames.CanApproveReimbursement),
        CanExecutePayments: await HasPermissionAsync(AppPermissionNames.CanExecutePayments));

    private IActionResult RedirectWithError(Guid id, string message, long? itemId = null)
    {
        TempData["ExpenseClaimError"] = financeUiLocalizer.Text(message);
        return itemId.HasValue
            ? RedirectToAction(nameof(Details), "ExpenseClaims", new { id }, $"expense-item-{itemId}")
            : RedirectToAction(nameof(Details), new { id });
    }
}
