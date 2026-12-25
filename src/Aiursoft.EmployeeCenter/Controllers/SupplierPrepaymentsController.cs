using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Models.SupplierPrepaymentViewModels;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class SupplierPrepaymentsController(EmployeeCenterDbContext db, UserManager<User> users,
    IAuthorizationService authorization, SupplierPrepaymentService service, StorageService storage, AttachmentService attachments,
    ImageProcessingService images, ApprovalCountService approvalCounts, FinanceUiLocalizer financeUiLocalizer) : Controller
{
    private async Task<bool> Allowed(string policy) => (await authorization.AuthorizeAsync(User, policy)).Succeeded;
    private Task<User?> Actor() => users.GetUserAsync(User);
    private async Task<bool> CanRequest() => await Allowed("CanCreatePayments") && await Allowed("CanViewPayables");

    [HttpGet]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Finance", CascadedLinksIcon = "shopping-cart", CascadedLinksOrder = 4, LinkText = "Supplier Prepayments", LinkOrder = 6)]
    public async Task<IActionResult> Index()
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        var manage = await Allowed("CanManagePurchaseContracts");
        var request = await CanRequest();
        var finance = await Allowed("CanApprovePayments");
        var cashier = await Allowed("CanExecutePayments");
        var readableContracts = PurchaseContractAccess.ReadableDutyContracts(db, actor.Id);
        var projectApprovals = SupplierPrepaymentProjectApproval.Actionable(db, actor.Id);
        var tasks = db.SupplierPrepaymentApprovalTasks.AsNoTracking().Where(t => t.AssigneeId == actor.Id);
        var requests = await db.SupplierPrepayments.AsNoTracking().Include(p => p.Milestone).ThenInclude(m => m!.PurchaseContract).ThenInclude(c => c!.Supplier)
            .Include(p => p.Milestone).ThenInclude(m => m!.PurchaseOrder)
            .Where(p => manage || request || p.RequestedById == actor.Id || (p.Milestone!.PurchaseContract!.UsesDutyWorkflow && readableContracts.Any(c => c.Id == p.Milestone.PurchaseContractId)) ||
                projectApprovals.Any(approval => approval.Id == p.Id) || tasks.Any(t => t.PrepaymentId == p.Id &&
                    (p.Status != SupplierPrepaymentStatus.PendingProjectApproval || t.Step != SupplierPrepaymentApprovalStep.ProjectManager || t.ActedById == actor.Id)) ||
                (finance && p.Status == SupplierPrepaymentStatus.PendingFinanceApproval) || (cashier && p.Status == SupplierPrepaymentStatus.Approved))
            .Where(p => !p.Milestone!.PurchaseContract!.UsesDutyWorkflow || readableContracts.Any(c => c.Id == p.Milestone.PurchaseContractId))
            .OrderByDescending(p => p.CreatedAt).ToListAsync();
        var milestones = manage || request ? await db.PurchaseContractPaymentMilestones.AsNoTracking()
            .Include(m => m.PurchaseContract).ThenInclude(c => c!.Supplier).Include(m => m.PurchaseOrder)
            .Where(m => !m.PurchaseContract!.UsesDutyWorkflow || readableContracts.Any(c => c.Id == m.PurchaseContractId))
            .OrderBy(m => m.DueDate).ToListAsync() : [];
        var contracts = manage ? await db.PurchaseContracts.AsNoTracking().Include(c => c.Supplier).Where(c => c.Status == PurchaseContractStatus.Active && !c.RequiresOwnerConfirmation).ToListAsync() : [];
        var orders = manage ? await db.PurchaseOrders.AsNoTracking().Where(o => o.PurchaseContractId != null &&
            o.BusinessStatus != PurchaseOrderBusinessStatus.Draft && o.BusinessStatus != PurchaseOrderBusinessStatus.Returned &&
            o.BusinessStatus != PurchaseOrderBusinessStatus.Rejected && o.BusinessStatus != PurchaseOrderBusinessStatus.Cancelled).ToListAsync() : [];
        return this.StackView(new SupplierPrepaymentIndexViewModel { Requests = requests, Milestones = milestones, Contracts = contracts, Orders = orders, CanManage = manage, CanRequest = request, ActionableApprovalIds = (await approvalCounts.GetActionableAdvanceApprovals(actor.Id, finance, cashier).Select(item => item.Id).ToListAsync()).ToHashSet(), ActionableMilestoneIds = request ? (await approvalCounts.GetActionableAdvanceMilestones(actor.Id).Select(item => item.Id).ToListAsync()).ToHashSet() : new HashSet<Guid>() });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanManagePurchaseContracts")]
    public async Task<IActionResult> CreateMilestone(MilestoneInput input)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(ModelState);
        return await Mutation(async () => { await service.CreateMilestoneAsync(input.ContractId, input.OrderId, input.Amount, input.Trigger, input.DueDate,
            input.RequiresInvoiceBeforePayment, actor, paymentTiming: input.PaymentTiming,
            invoiceRequirementConfirmed: input.InvoiceRequirementConfirmed); return RedirectToAction(nameof(Index)); });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanManagePurchaseContracts")]
    public async Task<IActionResult> CorrectMilestoneDueDate(MilestoneDueDateCorrectionInput input)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(ModelState);
        try
        {
            await service.CorrectMilestoneDueDateAsync(input.MilestoneId, input.ExpectedVersion,
                input.DueDate, input.Reason, actor);
            return RedirectToAction(nameof(Index));
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The milestone changed; reload before correcting the date."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
    }

    [HttpPost("[controller]/Request"), ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePayments")]
    [ActionName("Request")]
    public async Task<IActionResult> RequestPrepayment(Guid milestoneId)
    {
        if (!await Allowed("CanViewPayables")) return Forbid();
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        return await Mutation(async () => RedirectToAction(nameof(Details), new { id = (await service.CreateRequestAsync(milestoneId, actor, await CanRequest())).Id }));
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        var request = await db.SupplierPrepayments.AsNoTracking().Include(p => p.Milestone).ThenInclude(m => m!.PurchaseContract).ThenInclude(c => c!.Supplier)
            .Include(p => p.Milestone).ThenInclude(m => m!.PurchaseContract).ThenInclude(c => c!.BuyerCompanyEntity)
            .Include(p => p.Milestone).ThenInclude(m => m!.PurchaseOrder).SingleOrDefaultAsync(p => p.Id == id);
        if (request == null) return NotFound();
        if (request.Milestone!.PurchaseContract!.UsesDutyWorkflow && !await PurchaseContractAccess.ReadableDutyContracts(db, actor.Id).AnyAsync(c => c.Id == request.Milestone.PurchaseContractId)) return NotFound();
        var tasks = await db.SupplierPrepaymentApprovalTasks.AsNoTracking().Where(t => t.PrepaymentId == id).OrderBy(t => t.Step).ToListAsync();
        var finance = await Allowed("CanApprovePayments");
        var cashier = await Allowed("CanExecutePayments");
        var ap = await CanRequest();
        var manage = await Allowed("CanManagePurchaseContracts");
        var canApproveProject = await SupplierPrepaymentProjectApproval.Actionable(db, actor.Id).AnyAsync(p => p.Id == id);
        if (!request.Milestone!.PurchaseContract!.UsesDutyWorkflow && !manage && !ap && !finance && !cashier && request.RequestedById != actor.Id &&
            !canApproveProject && !tasks.Any(t => t.ActedById == actor.Id || (t.AssigneeId == actor.Id &&
                (request.Status != SupplierPrepaymentStatus.PendingProjectApproval || t.Step != SupplierPrepaymentApprovalStep.ProjectManager)))) return NotFound();
        if (request.Milestone!.PurchaseContract!.UsesDutyWorkflow)
            ap = ap && request.RequestedById == actor.Id &&
                await PurchaseContractAccess.WithExplicitDuty(db, "CanCreatePayments", DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id) &&
                await PurchaseContractAccess.WithExplicitDuty(db, "CanViewPayables", DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id);
        var offsets = await db.SupplierAdvanceOffsets.AsNoTracking().Include(o => o.Payable).Where(o => o.PrepaymentId == id).OrderBy(o => o.CreatedAt).ToListAsync();
        var company = request.CompanyEntityId;
        var currency = request.Currency;
        var accounts = await db.FinanceAccounts.AsNoTracking().Where(a => !a.IsArchived && a.CompanyEntityId == company && a.Currency == currency).ToListAsync();
        var payables = ap && request.Status == SupplierPrepaymentStatus.Paid ? await db.Payables.AsNoTracking().Include(p => p.DeliveryAcceptance)
            .Where(p => p.SupplierId == request.SupplierId && p.BuyerCompanyEntityId == company && p.Currency == currency && p.Status != PayableStatus.Cancelled && p.Status != PayableStatus.Settled && p.DeliveryAcceptance!.PurchaseOrderId == request.Milestone!.PurchaseOrderId && p.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved).ToListAsync() : [];
        var newWorkflow = request.Milestone!.PurchaseContract!.UsesDutyWorkflow;
        if (newWorkflow) finance = finance && await PurchaseContractAccess.WithExplicitDuty(db, Aiursoft.EmployeeCenter.Authorization.AppPermissionNames.CanApprovePayments, DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id);
        var financeEligible = newWorkflow && await service.FinanceQueue(actor.Id).AnyAsync(p => p.Id == id);
        var cashierEligible = newWorkflow && await service.CashierQueue(actor.Id).AnyAsync(p => p.Id == id);
        var canExecute = (!newWorkflow || (cashierEligible && request.CashierOwnerId == actor.Id)) && cashier && !actor.Id.Contains('/') && !actor.Id.Contains('\\') && request.Status == SupplierPrepaymentStatus.Approved && request.RequestedById != actor.Id && request.ProjectApprovedById != actor.Id && request.FinanceApprovedById != actor.Id;
        var latestReturn = await db.AuditEntries.AsNoTracking().Where(a => a.TargetType == "SupplierPrepayment" && a.TargetId == id.ToString() && a.Action == "ReturnedToAccountsPayable")
            .OrderByDescending(a => a.Id).Select(a => a.AfterJson).FirstOrDefaultAsync();
        var returnReason = latestReturn == null ? null : System.Text.Json.JsonDocument.Parse(latestReturn).RootElement.GetProperty("Reason").GetString();
        return this.StackView(new SupplierPrepaymentDetailsViewModel { Request = request, Tasks = tasks, Offsets = offsets, Payables = payables,
            DutyAssignmentStatus = newWorkflow && request.Status is (SupplierPrepaymentStatus.PendingFinanceApproval or SupplierPrepaymentStatus.Approved)
                ? await DutyAssignment.StatusAsync(db, "SupplierPrepayment", id.ToString(), request.Status == SupplierPrepaymentStatus.PendingFinanceApproval ? request.FinanceOwnerId : request.CashierOwnerId,
                    await DutyAssignment.EligibleAsync(db, request.Status == SupplierPrepaymentStatus.PendingFinanceApproval ? "CanApprovePayments" : "CanExecutePayments",
                        user => (request.Status == SupplierPrepaymentStatus.PendingFinanceApproval ? service.FinanceQueue(user) : service.CashierQueue(user)).Where(p => p.Id == id))) : null,
            ReturnReason = returnReason,
            CanResubmit = newWorkflow && request.Status == SupplierPrepaymentStatus.Rejected && request.RequestedById == actor.Id && request.Milestone.PurchaseContract.AccountsPayableOwnerId == actor.Id &&
                await PurchaseContractAccess.WithExplicitDuty(db, "CanCreatePayments", DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id) &&
                await PurchaseContractAccess.WithExplicitDuty(db, "CanViewPayables", DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id),
            CanClaimFinance = financeEligible && request.FinanceOwnerId == null,
            CanClaimCashier = cashierEligible && request.CashierOwnerId == null,
            People = await db.Users.Where(u => u.Id == request.RequestedById || u.Id == request.ProjectApprovedById || u.Id == request.FinanceApprovedById || u.Id == request.ExecutedById || u.Id == request.CashierOwnerId || u.Id == request.FinanceOwnerId || tasks.Select(t => t.AssigneeId).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName),
            SourceAccounts = cashier ? accounts.Where(a => a.AccountType == FinanceAccountType.Asset && !a.IsSupplierAdvanceAccount).ToList() : [],
            AdvanceAccounts = cashier || finance ? accounts.Where(a => a.AccountType == FinanceAccountType.Asset && a.IsSupplierAdvanceAccount && (request.AdvanceAccountId == null || request.Status != SupplierPrepaymentStatus.Paid || a.Id == request.AdvanceAccountId)).ToList() : [],
            PayableAccounts = finance ? accounts.Where(a => a.AccountType == FinanceAccountType.Liability).ToList() : [],
            CanApproveProject = canApproveProject,
            CanApproveFinance = (!newWorkflow || (financeEligible && request.FinanceOwnerId == actor.Id)) && finance && request.Status == SupplierPrepaymentStatus.PendingFinanceApproval && request.RequestedById != actor.Id && request.ProjectApprovedById != actor.Id,
            CanConfirmOffsets = finance && request.RequestedById != actor.Id,
            CanExecute = canExecute,
            VoucherUploadUrl = canExecute ? storage.GetProcurementEvidenceUploadUrl(VoucherFolder(id, actor.Id), subjectUserId: actor.Id) : null,
            CanRequest = ap });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ReturnRequest(Guid id, long version, string reason)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        return await Mutation(async () => { await service.ReturnRequestAsync(id, version, reason, actor); return RedirectToAction(nameof(Details), new { id }); });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePayments")]
    public async Task<IActionResult> Resubmit(Guid id, long version, string reason)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        return await Mutation(async () => { await service.ResubmitRequestAsync(id, version, reason, actor); return RedirectToAction(nameof(Details), new { id }); });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanApprovePayments")]
    public async Task<IActionResult> ClaimFinance(Guid id, long version)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        return await Mutation(async () => { await service.ClaimFinanceAsync(id, version, actor); return RedirectToAction(nameof(Details), new { id }); });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanExecutePayments")]
    public async Task<IActionResult> ClaimCashier(Guid id, long version)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        return await Mutation(async () => { await service.ClaimCashierAsync(id, version, actor); return RedirectToAction(nameof(Details), new { id }); });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(Guid id, SupplierPrepaymentApprovalStep step)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        if (!Enum.IsDefined(step)) return BadRequest();
        if (step == SupplierPrepaymentApprovalStep.Finance && !await Allowed("CanApprovePayments")) return Forbid();
        return await Mutation(async () => { await service.ApproveAsync(id, step, actor, await Allowed("CanApprovePayments")); return RedirectToAction(nameof(Details), new { id }); });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanExecutePayments")]
    public async Task<IActionResult> Execute(Guid id, ExecuteInput input)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        if (!input.RecipientVerified)
            return BadRequest(financeUiLocalizer.Text("Confirm the full recipient account against the actual transfer."));
        if (!ModelState.IsValid)
        {
            if (ModelState.ContainsKey(nameof(ExecuteInput.VoucherPath)) &&
                ModelState[nameof(ExecuteInput.VoucherPath)]?.Errors.Count > 0)
                return BadRequest(financeUiLocalizer.Text("Upload the original payment voucher."));
            if (ModelState.ContainsKey(nameof(ExecuteInput.BankReference)) &&
                ModelState[nameof(ExecuteInput.BankReference)]?.Errors.Count > 0)
                return BadRequest(financeUiLocalizer.Text("Bank transfer reference cannot exceed 100 characters."));
            return BadRequest(financeUiLocalizer.Text("Select the actual debited account and the dedicated supplier advance account."));
        }
        var request = await db.SupplierPrepayments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id);
        if (request == null) return NotFound();
        if (actor.Id.Contains('/') || actor.Id.Contains('\\') || request.Status != SupplierPrepaymentStatus.Approved || request.RequestedById == actor.Id ||
            request.ProjectApprovedById == actor.Id || request.FinanceApprovedById == actor.Id) return Forbid();
        var prefix = VoucherFolder(id, actor.Id) + "/";
        if (!input.VoucherPath.StartsWith(prefix, StringComparison.Ordinal) ||
            input.VoucherPath[prefix.Length..] != Path.GetFileName(input.VoucherPath) ||
            !new[] { ".pdf", ".jpg", ".jpeg", ".png" }.Contains(Path.GetExtension(input.VoucherPath), StringComparer.OrdinalIgnoreCase))
            return BadRequest("Upload a voucher for this request using your private cashier upload control.");
        string file;
        try { file = storage.GetVaultSubfolderFilePhysicalPath(input.VoucherPath, VoucherFolder(id, actor.Id)); }
        catch (ArgumentException) { return BadRequest("Invalid voucher path."); }
        if (!System.IO.File.Exists(file)) return BadRequest(financeUiLocalizer.Text("Upload the original payment voucher."));
        await using (var voucher = System.IO.File.OpenRead(file))
        {
            if (voucher.Length is 0 or > 20 * 1024 * 1024) return BadRequest("Invalid voucher size.");
            var signature = new byte[8];
            var read = await voucher.ReadAsync(signature);
            var extension = Path.GetExtension(file);
            var valid = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? read >= 5 && signature.AsSpan(0, 5).SequenceEqual("%PDF-"u8) :
                extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ? read == 8 && signature.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) :
                read >= 3 && signature.AsSpan(0, 3).SequenceEqual(new byte[] { 255, 216, 255 });
            if (!valid) return BadRequest("Voucher content does not match its file type.");
        }
        if (!Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && !await images.IsValidImageAsync(file))
            return BadRequest("The voucher is not a valid image.");
        return await Mutation(async () =>
        {
            var existing = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a =>
                a.StorageArea == AttachmentStorageArea.Vault && a.StoragePath == input.VoucherPath);
            if (existing != null && (existing.UploadedById != actor.Id || existing.DeletedAt != null))
                return BadRequest("The voucher does not belong to this cashier or is unavailable.");
            if (existing != null)
            {
                if (existing.Size != new FileInfo(file).Length) return BadRequest("The voucher changed after registration.");
                await using var stream = System.IO.File.OpenRead(file);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
                if (hash != existing.Sha256) return BadRequest("Voucher integrity check failed.");
            }
            else
            {
                await attachments.RegisterExistingAsync(input.VoucherPath, AttachmentStorageArea.Vault, Path.GetFileName(input.VoucherPath),
                    Path.GetExtension(input.VoucherPath).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "application/pdf" : "image/" + (Path.GetExtension(input.VoucherPath).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "png" : "jpeg"), actor);
            }
            await service.ExecuteAsync(id, input.SourceAccountId, input.AdvanceAccountId, input.BankReference, input.VoucherPath, actor, await Allowed("CanExecutePayments"));
            return RedirectToAction(nameof(Details), new { id });
        });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePayments")]
    public async Task<IActionResult> ProposeOffset(Guid id, OffsetInput input)
    {
        if (!await Allowed("CanViewPayables")) return Forbid();
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(ModelState);
        return await Mutation(async () => { await service.ProposeOffsetAsync(id, input.PayableId, input.Amount, actor, await CanRequest()); return RedirectToAction(nameof(Details), new { id }); });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanApprovePayments")]
    public async Task<IActionResult> ConfirmOffset(Guid id, Guid offsetId, ConfirmOffsetInput input)
    {
        var actor = await Actor();
        if (actor == null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(ModelState);
        if (!await db.SupplierAdvanceOffsets.AnyAsync(o => o.Id == offsetId && o.PrepaymentId == id)) return NotFound();
        return await Mutation(async () => { await service.ConfirmOffsetAsync(offsetId, input.AdvanceAccountId, input.PayableAccountId, actor, await Allowed("CanApprovePayments")); return RedirectToAction(nameof(Details), new { id }); });
    }

    private static string VoucherFolder(Guid prepaymentId, string actorId) => $"business-attachments/{actorId}/supplier-prepayments/{prepaymentId:D}";

    private async Task<IActionResult> Mutation(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The record changed concurrently. Reload and review before retrying."); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or ArgumentException) { return BadRequest(financeUiLocalizer.Text(ex.Message)); }
    }
}
