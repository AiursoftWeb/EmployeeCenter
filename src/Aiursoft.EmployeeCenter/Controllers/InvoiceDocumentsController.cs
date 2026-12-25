using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.InvoiceDocumentViewModels;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class InvoiceDocumentsController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    AttachmentAccessService attachmentAccessService,
    InvoiceDocumentService invoiceDocumentService,
    InvoiceDuplicateService duplicateService) : Controller
{
    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Expense Claims",
        CascadedLinksIcon = "receipt",
        CascadedLinksOrder = 6,
        LinkText = "Invoice Documents",
        LinkOrder = 3)]
    [FinancePageTitle("Invoice Documents")]
    public async Task<IActionResult> Index()
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        // This is the applicant's personal invoice library. Approvers inspect invoice evidence from each claim review,
        // where claim-level authorization and the approval context are both enforced.
        var documents = await dbContext.InvoiceDocuments.AsNoTracking()
            .Include(item => item.ExpenseClaim)
            .Include(item => item.PrimaryAttachment)
            .Include(item => item.ProcessingJob)
            .Where(item => item.ExpenseClaimId.HasValue && item.ExpenseClaim != null && item.ExpenseClaim.SubmitterId == user.Id)
            .OrderByDescending(item => item.CreationTime)
            .ToListAsync();
        var attachmentIds = documents.Select(item => item.PrimaryAttachmentId).ToArray();
        var activeInvoiceLinks = (await dbContext.AttachmentLinks.AsNoTracking()
                .Where(link => attachmentIds.Contains(link.AttachmentId) &&
                    link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                    link.Category == AttachmentCategory.Invoice &&
                    link.RemovedAt == null)
                .Select(link => new { link.AttachmentId, link.OwnerId })
                .ToListAsync())
            .Select(link => (link.AttachmentId, link.OwnerId))
            .ToHashSet();
        documents = documents.Where(item => item.ExpenseClaimId.HasValue && item.PrimaryAttachment?.DeletedAt == null &&
            activeInvoiceLinks.Contains((item.PrimaryAttachmentId, item.ExpenseClaimId.Value.ToString()))).ToList();
        return this.StackView(new InvoiceDocumentIndexViewModel { Documents = documents });
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, long? targetItemId = null)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var document = await dbContext.InvoiceDocuments.AsNoTracking()
            .Include(item => item.ExpenseClaim)
            .Include(item => item.PrimaryAttachment)
            .Include(item => item.ProcessingJob)
            .Include(item => item.Extractions).ThenInclude(item => item.Candidates)
            .Include(item => item.ConfirmationRecords)
            .Include(item => item.Allocations).ThenInclude(item => item.ExpenseItem)
            .SingleOrDefaultAsync(item => item.Id == id);
        if (document == null || !document.ExpenseClaimId.HasValue || !await CanReadClaimAsync(document.ExpenseClaimId.Value, user)) return NotFound();
        if (!await ValidTargetAsync(id, targetItemId)) return NotFound();
        var canEdit = document.ExpenseClaim?.SubmitterId == user.Id &&
                      document.ExpenseClaim.BusinessStatus is ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn;
        var canResolveDuplicates = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveReimbursement)).Succeeded;
        var duplicateCandidates = canResolveDuplicates
            ? await dbContext.InvoiceDuplicateCandidates.AsNoTracking().Where(value => value.FirstDocumentId == id || value.SecondDocumentId == id).OrderByDescending(value => value.DetectedAt).ToListAsync()
            : [];
        var latestExtraction = document.Extractions.OrderByDescending(item => item.Revision).FirstOrDefault();
        var compliance = await ExpenseInvoiceCompliance.EvaluateAsync(dbContext, document.ExpenseClaimId.Value);
        return this.StackView(new InvoiceDocumentDetailsViewModel
        {
            Document = document,
            TargetItemId = targetItemId,
            LatestExtraction = latestExtraction,
            Candidates = latestExtraction?.Candidates.OrderBy(value => value.Field).ToList() ?? [],
            ConfirmationRecords = document.ConfirmationRecords.OrderByDescending(value => value.ConfirmedAt).ToList(),
            DuplicateCandidates = duplicateCandidates,
            ExpenseItems = await dbContext.ExpenseItems.AsNoTracking()
                .Where(item => item.ExpenseClaimId == document.ExpenseClaimId && !item.IsDeleted)
                .OrderBy(item => item.Sequence).ToListAsync(),
            Coverage = compliance.Items.SingleOrDefault(value => value.ItemId == document.ExpenseItemId),
            MatchingWarnings = compliance.Items.SingleOrDefault(value => value.ItemId == document.ExpenseItemId)?.Warnings ?? [],
            IsHistoricalAllocationDocument = document.Allocations.Count > 0,
            CurrencyOptions = [],
            CanEdit = canEdit,
            CanResolveDuplicates = canResolveDuplicates,
            PageTitle = document.InvoiceNumber ?? "Invoice Document"
        });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public IActionResult Queue(Guid claimId, Guid attachmentId) => StatusCode(StatusCodes.Status410Gone,
        "Invoice files must be attached from a specific expense item so their single-item ownership is recorded automatically.");

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Confirm(ConfirmInvoiceDocumentViewModel model)
    {
        return StatusCode(StatusCodes.Status410Gone, InvoiceDocumentService.ManualWorkflowDisabledMessage);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Allocate(AllocateInvoiceViewModel model)
    {
        return StatusCode(StatusCodes.Status410Gone, InvoiceDocumentService.ManualWorkflowDisabledMessage);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public IActionResult ReleaseAllocation([FromRoute] Guid id, [FromForm] long allocationId, long? targetItemId = null, bool returnToClaim = false) =>
        StatusCode(StatusCodes.Status410Gone, InvoiceDocumentService.ManualWorkflowDisabledMessage);

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanApproveReimbursement)]
    public async Task<IActionResult> ResolveDuplicate(ResolveInvoiceDuplicateViewModel model)
    {
        if (!ModelState.IsValid) return BadRequest("Enter a valid duplicate resolution.");
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await duplicateService.ResolveAsync(model.Id, model.Version, model.Disposition, model.Comment, user, true);
            return RedirectToAction(nameof(Details), new { id = model.DocumentId });
        }
        catch (Exception exception) when (exception is KeyNotFoundException or UnauthorizedAccessException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The duplicate candidate changed concurrently."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Requeue(Guid id, long? targetItemId = null)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            if (!await ValidTargetAsync(id, targetItemId)) return NotFound();
            await invoiceDocumentService.RequeueAsync(id, user);
            return RedirectToAction(nameof(Details), new { id, targetItemId });
        }
        catch (Exception exception) when (exception is KeyNotFoundException or UnauthorizedAccessException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The invoice processing job changed concurrently."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
    }

    private async Task<bool> ValidTargetAsync(Guid documentId, long? itemId) => !itemId.HasValue ||
        await dbContext.ExpenseItems.AnyAsync(item => item.Id == itemId && !item.IsDeleted &&
            dbContext.InvoiceDocuments.Any(document => document.Id == documentId && document.ExpenseClaimId == item.ExpenseClaimId));

    private async Task<bool> CanReadClaimAsync(Guid claimId, User user) =>
        await attachmentAccessService.CanReadOwnerAsync(
            AttachmentOwnerType.ExpenseClaim,
            claimId.ToString(),
            user,
            new AttachmentAccessContext(
                CanApproveExpenseClaims: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveReimbursement)).Succeeded,
                CanExecutePayments: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanExecutePayments)).Succeeded));
}
