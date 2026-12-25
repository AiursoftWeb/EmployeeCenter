using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Models.ProcurementViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class PurchaseContractsController(EmployeeCenterDbContext dbContext, UserManager<User> userManager, IAuthorizationService authorizationService, ProcurementService procurementService, AttachmentService attachmentService, AttachmentAccessService attachmentAccessService, StorageService storageService, CurrencyService currencyService, FinanceUiLocalizer financeUiLocalizer, AuditService auditService, OutboxService outboxService, ApprovalCountService approvalCounts, ProjectFinanceService projectFinanceService) : Controller
{
	[HttpGet]
	[RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Procurement Management", CascadedLinksIcon = "truck", CascadedLinksOrder = 4, LinkText = "Procurement Prepayments", LinkOrder = 2)]
	[FinancePageTitle("Procurement Prepayments")]
	public async Task<IActionResult> Index()
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		bool canManage = await HasPermissionAsync("CanManagePurchaseContracts");
        bool canCreate = await HasPermissionAsync("CanCreatePurchaseContracts");
        var dutyQueue = PurchaseContractAccess.ReadableDutyContracts(dbContext, user.Id);
		List<PurchaseContract> contracts = await (from item in dbContext.PurchaseContracts.AsNoTracking().Include((PurchaseContract item) => item.Project).Include((PurchaseContract item) => item.Supplier)
			where item.Status != PurchaseContractStatus.Cancelled && (dutyQueue.Any(c => c.Id == item.Id) || canManage || item.CreatedById == user.Id || item.Project!.CreatedById == user.Id || item.Project!.ManagerId == user.Id || item.Project!.Members.Any((ProjectMember member) => member.UserId == user.Id && member.IsActive))
			orderby item.CreationTime descending
			select item).Where(item => !item.UsesDutyWorkflow || dutyQueue.Any(d => d.Id == item.Id)).ToListAsync();
        var access = await AccessAsync();
        access = access with { CanExecuteProcurement = await HasPermissionAsync("CanExecuteProcurement") };
        var readableOrders = attachmentAccessService.ReadablePurchaseOrders(user.Id, access);
        var originals = await (from order in readableOrders
            join link in dbContext.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
                on order.Id.ToString().ToLower() equals link.OwnerId.ToLower()
            where link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.Category == AttachmentCategory.Contract &&
                link.RemovedAt == null && link.Attachment != null && link.Attachment.DeletedAt == null &&
                link.Attachment.ScanStatus != AttachmentScanStatus.Rejected && link.Attachment.StorageArea == AttachmentStorageArea.Vault
            orderby order.CreationTime descending, link.Attachment!.OriginalFileName
            select new OrderContractOriginal(order.Id, order.OrderNo, link.AttachmentId, link.Attachment!.OriginalFileName,
                order.PurchaseContractId, order.PurchaseContract != null ? order.PurchaseContract.ContractNo : null))
            .Distinct().ToListAsync();
		return this.StackView(new PurchaseContractIndexViewModel
		{
			Contracts = contracts,
            OrderOriginals = originals,
            CanManage = canCreate,
            CanCreate = canCreate,
            ReviewableContractIds = canManage
                ? (await approvalCounts.GetActionablePurchaseContracts(user.Id)
                    .Where(item => item.ConfirmationAssigneeId == user.Id && item.CreatedById != user.Id)
                    .Select(item => item.Id).ToListAsync()).ToHashSet()
                : new HashSet<Guid>(),
            DeletableContractIds = canCreate
                ? (await dbContext.PurchaseContracts.AsNoTracking()
                    .Where(item => item.Status == PurchaseContractStatus.Draft && item.ConfirmationAssigneeId == null && (!item.UsesDutyWorkflow || item.DutyStage == ProcurementDutyStage.Draft || item.DutyStage == ProcurementDutyStage.Returned) && item.CreatedById == user.Id && item.Project!.ManagerId == user.Id &&
                        !dbContext.PurchaseOrders.Any(order => order.PurchaseContractId == item.Id) &&
                        !dbContext.PurchaseContractPaymentMilestones.Any(milestone => milestone.PurchaseContractId == item.Id))
                    .Select(item => item.Id).ToListAsync()).ToHashSet()
                : new HashSet<Guid>(),
            ActionableContracts = await approvalCounts.GetActionablePurchaseContracts(user.Id).Include(item => item.Project).Include(item => item.Supplier).ToListAsync()
		});
	}

	[HttpGet]
	[Authorize(Policy = "CanCreatePurchaseContracts")]
	[FinancePageTitle("Create Procurement Prepayment Arrangement")]
	public async Task<IActionResult> Create()
	{
		PurchaseContractEditorViewModel model = new PurchaseContractEditorViewModel();
		await PopulateAsync(model);
		return this.StackView(model);
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseContracts")]
	[FinancePageTitle("Create Procurement Prepayment Arrangement")]
	public async Task<IActionResult> Create(PurchaseContractEditorViewModel model, ContractPaymentTiming timing, string? terms)
	{
        model.PaymentTiming = Request.Form.ContainsKey("timing") ? timing : model.PaymentTiming;
        model.PaymentTerms = Request.Form.ContainsKey("terms") ? terms : model.PaymentTerms;
        terms = model.PaymentTerms;
        ModelState.Remove(nameof(model.PaymentTerms));
        if (model.PaymentTiming is not (ContractPaymentTiming.BeforeDelivery or ContractPaymentTiming.Staged))
            ModelState.AddModelError("timing", financeUiLocalizer.Text("New procurement prepayment arrangements require full advance payment or stages including an advance. Use purchase orders for acceptance-first purchases."));
        if (string.IsNullOrWhiteSpace(terms) || terms.Length > 1000)
            ModelState.AddModelError("terms", "请填写不超过 1000 字的完整合同付款条款原文。");
		if (model.Stages.Count is < 1 or > 20 || model.Stages.Select((stage, index) =>
                Request.Form[$"stages[{index}].RequiresInvoiceBeforePayment"].ToString()).Any(value => value is not ("true" or "false")))
            ModelState.AddModelError(string.Empty, "请填写付款节点，并明确选择每个节点的发票要求，不得根据条款推测。");
        if (!base.ModelState.IsValid)
		{
			await PopulateAsync(model);
			return this.StackView(model);
		}
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			ProcurementService procurementService2 = procurementService;
			int projectId = model.ProjectId;
			int supplierId = model.SupplierId;
			int buyerCompanyEntityId = model.BuyerCompanyEntityId;
			int? archiveContractId = model.ArchiveContractId;
			string? externalContractNo = model.ExternalContractNo;
			string name = model.Name;
			decimal contractAmount = model.ContractAmount;
			string currency = model.Currency;
			DateTime signedAt = model.SignedAt;
			DateTime? effectiveUntil = model.EffectiveUntil;
			string? paymentTerms = model.PaymentTerms;
			User actor = user;
			return RedirectToAction("Details", new
			{
				id = (await procurementService2.CreateContractAsync(projectId, supplierId, buyerCompanyEntityId, archiveContractId, externalContractNo, name, contractAmount, currency, signedAt, effectiveUntil, paymentTerms, actor, await HasPermissionAsync("CanViewContractHistory"), paymentTiming: model.PaymentTiming, stages: model.Stages)).Id
			});
		}
		catch (UnauthorizedAccessException) { return Forbid(); }
		catch (Exception ex) when (((ex is InvalidOperationException || ex is DbUpdateException) ? 1 : 0) != 0)
		{
            var error = ex is PrepaymentDraftBudgetException budgetError
                ? financeUiLocalizer.Format("Prepayment draft exceeds budget: available {0} {3}; entered {1} {3}; shortfall {2} {3}. Drafts do not reserve budget. Adjust the amount before saving.",
                    budgetError.Available, budgetError.Entered, budgetError.Shortfall, budgetError.Currency)
                : ex.Message == "Activate a project budget before saving a procurement prepayment draft."
                    ? financeUiLocalizer.Text(ex.Message) : PaymentPlanError(ex.Message);
            base.ModelState.AddModelError(string.Empty, error);
			await PopulateAsync(model);
			return this.StackView(model);
		}
	}

	[HttpGet]
	public Task<IActionResult> Details(Guid id) => RenderDetailsAsync(id);

    private async Task<IActionResult> RenderDetailsAsync(Guid id, ContractPaymentPlanInput? postedPlan = null)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		bool canManage = await HasPermissionAsync("CanManagePurchaseContracts");
        bool canViewLegal = await HasPermissionAsync("CanViewContractHistory");
		PurchaseContract? contract = await dbContext.PurchaseContracts.AsNoTracking()
			.SingleOrDefaultAsync(item => item.Id == id);
		if (contract != null)
		{
			contract.Project = await dbContext.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == contract.ProjectId);
			contract.Supplier = await dbContext.Suppliers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == contract.SupplierId);
			contract.BuyerCompanyEntity = await dbContext.CompanyEntities.AsNoTracking().SingleOrDefaultAsync(item => item.Id == contract.BuyerCompanyEntityId);
			if (contract.ArchiveContractId.HasValue)
				contract.ArchiveContract = await dbContext.Contracts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == contract.ArchiveContractId);
		}
		if (contract == null || (!await PurchaseContractAccess.ReadableDutyContracts(dbContext, user.Id).AnyAsync(c => c.Id == id) && !canManage && contract.CreatedById != user.Id &&
			contract.Project?.CreatedById != user.Id && contract.Project?.ManagerId != user.Id &&
			!await dbContext.ProjectMembers.AnyAsync(member => member.ProjectId == contract.ProjectId && member.UserId == user.Id && member.IsActive)))
		{
			return NotFound();
		}
        if (contract.UsesDutyWorkflow && !await PurchaseContractAccess.ReadableDutyContracts(dbContext, user.Id).AnyAsync(c => c.Id == id)) return NotFound();
		Contract? archiveContract = contract.ArchiveContract;
		bool flag = archiveContract != null && !archiveContract.IsPublic;
		bool flag2 = flag;
		if (flag2)
		{
			flag2 = !(await HasPermissionAsync("CanViewContractHistory"));
		}
		if (flag2)
		{
			contract.ArchiveContract = null;
		}
		var links = await (from link in dbContext.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
			where link.OwnerType == AttachmentOwnerType.PurchaseContract && link.OwnerId.ToLower() == id.ToString() && link.RemovedAt == null
			orderby link.Category select link).ToListAsync();
		return this.StackView(new PurchaseContractDetailsViewModel
		{
			Contract = contract, PostedPlan = postedPlan,
            CanClaimDuty = contract.UsesDutyWorkflow && (contract.DutyStage == ProcurementDutyStage.AccountsPayable ? contract.AccountsPayableOwnerId == null : contract.ConfirmationAssigneeId == null) && await PurchaseContractAccess.DutyQueue(dbContext, user.Id).AnyAsync(c => c.Id == id),
            DutyOwnerName = await dbContext.Users.Where(u => u.Id == (contract.DutyStage == ProcurementDutyStage.AccountsPayable ? contract.AccountsPayableOwnerId : contract.ConfirmationAssigneeId)).Select(u => u.DisplayName).FirstOrDefaultAsync(),
            DutyAssignmentStatus = contract.UsesDutyWorkflow && contract.DutyStage is (ProcurementDutyStage.Procurement or ProcurementDutyStage.Finance or ProcurementDutyStage.AccountsPayable)
                ? await DutyAssignment.StatusAsync(dbContext, "PurchaseContract", id.ToString(), contract.DutyStage == ProcurementDutyStage.AccountsPayable ? contract.AccountsPayableOwnerId : contract.ConfirmationAssigneeId, await DutyAssignment.ContractActorsAsync(dbContext, contract)) : null,
            LinkedOrders = await dbContext.PurchaseOrders.AsNoTracking().Where(o => o.PurchaseContractId == id).ToListAsync(),
            CanManage = await PurchaseContractAccess.CanEditAsync(dbContext, contract, user.Id),
            CanManageArchives = canManage,
            CanCorrectLegacyContracts = await HasPermissionAsync(AppPermissionNames.CanCorrectLegacyPurchaseContracts),
            ProcurementApprovers = await PurchaseContractAccess.Reviewers(dbContext).Where(item => item.Id != user.Id && item.Id != contract.CreatedById && item.Id != contract.Project!.ManagerId).OrderBy(item => item.DisplayName).ToListAsync(),
            Budget = await BudgetSummaryAsync(contract.ProjectId),
            Reservation = await projectFinanceService.GetContractReservationAsync(contract.Id),
            CanConfirm = contract.UsesDutyWorkflow ? contract.Status == PurchaseContractStatus.Draft && contract.ConfirmationAssigneeId == user.Id && await PurchaseContractAccess.DutyQueue(dbContext, user.Id).AnyAsync(c => c.Id == id) : canManage && contract.Status == PurchaseContractStatus.Draft && contract.ConfirmationSubmittedAt != null && contract.ConfirmationAssigneeId == user.Id && contract.CreatedById != user.Id && contract.Project?.ManagerId != user.Id, Attachments = links,
			AttachmentUploadUrl = await PurchaseContractAccess.CanEditAsync(dbContext, contract, user.Id) && contract.Status == PurchaseContractStatus.Draft && contract.ConfirmationAssigneeId == null && (!contract.UsesDutyWorkflow || contract.DutyStage is ProcurementDutyStage.Draft or ProcurementDutyStage.Returned) ? UploadUrl(user.Id) : null,
			CanArchive = canManage && await HasPermissionAsync("CanCreateContract") && await HasPermissionAsync("CanViewContractHistory"),
            AvailableArchives = canManage ? await dbContext.Contracts.AsNoTracking().Where(item => item.IsPublic || canViewLegal).ToListAsync() : [],
            PageTitle = financeUiLocalizer.Text("Procurement Prepayment Arrangement") + " — " + contract.ContractNo
		});
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseContracts")]
	public async Task<IActionResult> DeleteDraft(Guid id, long version, string reason)
	{
		var actor = await userManager.GetUserAsync(User);
		if (actor == null) return Unauthorized();
		try
		{
			if (!ModelState.IsValid) throw new InvalidOperationException("Provide a valid version and deletion reason.");
			await procurementService.DeleteContractDraftAsync(id, version, reason, actor, await HasPermissionAsync("CanCreatePurchaseContracts"));
			TempData["ContractDraftSuccess"] = "采购预付安排草稿已移出列表，数据、附件和审计记录已保留。";
			return RedirectToAction(nameof(Index));
		}
		catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
		catch (DbUpdateConcurrencyException)
		{
			TempData["ContractDraftError"] = "合同已发生变化，请刷新后重试。";
			return RedirectToAction(nameof(Details), new { id });
		}
		catch (InvalidOperationException exception)
		{
			TempData["ContractDraftError"] = exception.Message;
			return RedirectToAction(nameof(Details), new { id });
		}
	}

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "CanCreatePurchaseContracts")]
    public async Task<IActionResult> Cancel(Guid id, long version, string reason)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        try
        {
            if (!ModelState.IsValid) return BadRequest();
            await procurementService.CancelContractAsync(id, version, reason, actor);
            return RedirectToAction(nameof(Index));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception exception) when (exception is InvalidOperationException or DbUpdateException)
        {
            TempData["ContractDraftError"] = exception.Message;
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanManagePurchaseContracts")]
    public async Task<IActionResult> LinkArchive(Guid id, long version, int archiveId)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == id);
        if (contract == null) return NotFound();
        if (contract.Version != version) return Conflict("Contract changed; reload.");
        if (contract.ArchiveContractId != null) return Conflict("Existing archive linkage is retained for audit.");
        var canViewPrivate = await HasPermissionAsync("CanViewContractHistory");
        if (!await dbContext.Contracts.AnyAsync(item => item.Id == archiveId && (item.IsPublic || canViewPrivate))) return NotFound();
        contract.ArchiveContractId = archiveId;
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseContract", id.ToString(), "ExistingArchiveLinked", actor, after: new { archiveId });
        await dbContext.SaveChangesAsync();
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanManagePurchaseContracts")]
    public async Task<IActionResult> ArchiveOriginal(Guid id, long version, Guid attachmentId)
    {
        if (!await HasPermissionAsync("CanCreateContract") || !await HasPermissionAsync("CanViewContractHistory")) return Forbid();
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == id);
        if (contract == null) return NotFound();
        if (contract.Version != version) return Conflict("Contract changed; reload.");
        if (contract.ArchiveContractId != null) return Conflict("This purchase contract already has an archive.");
        var evidence = await dbContext.AttachmentLinks.Where(link => link.OwnerType == AttachmentOwnerType.PurchaseContract &&
            link.OwnerId.ToLower() == id.ToString() && link.AttachmentId == attachmentId && link.Category == AttachmentCategory.Contract &&
            link.RemovedAt == null).Select(link => link.Attachment).FirstOrDefaultAsync();
        if (evidence is not { StorageArea: AttachmentStorageArea.Vault, DeletedAt: null } || evidence.ScanStatus == AttachmentScanStatus.Rejected)
            return BadRequest("Select a valid linked signed original.");
        try
        {
            var path = storageService.GetFilePhysicalPath(evidence.StoragePath, isVault: true);
            if (!System.IO.File.Exists(path) || new FileInfo(path).Length != evidence.Size) return BadRequest("The original is missing or changed.");
            await using var file = System.IO.File.OpenRead(path);
            if (!string.Equals(Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file)), evidence.Sha256, StringComparison.OrdinalIgnoreCase))
                return BadRequest("Original integrity check failed.");
            await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync() : null;
            var archive = new Contract { Name = contract.Name, FilePath = evidence.StoragePath,
                IsPublic = false, Status = ContractStatus.Active };
            dbContext.Contracts.Add(archive);
            contract.ArchiveContract = archive;
            contract.UpdateTime = DateTime.UtcNow;
            auditService.Append("PurchaseContract", id.ToString(), "SignedOriginalArchived", actor,
                metadata: new { attachmentId, Private = true });
            outboxService.Enqueue("PurchaseContractArchived", new { contract.Id, attachmentId });
            await dbContext.SaveChangesAsync();
            if (transaction != null) await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload."); }
        catch (IOException) { return BadRequest("Could not verify signed original."); }
        catch (ArgumentException) { return BadRequest("Invalid original path."); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePurchaseContracts")]
    public async Task<IActionResult> SaveStages(Guid id, long version, List<ContractPaymentPlanStage> stages)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        if (!ModelState.IsValid || stages.Count is < 1 or > 20 ||
            stages.Select((stage, index) => Request.Form[$"stages[{index}].RequiresInvoiceBeforePayment"].ToString())
                .Any(value => value is not ("true" or "false")))
            return BadRequest("Enter valid structured stages and explicitly choose each invoice requirement.");
        try { await procurementService.SaveContractStagesAsync(id, version, stages, actor); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePurchaseContracts")]
    public async Task<IActionResult> UpdateDraftPaymentPlan(Guid id, long version, ContractPaymentTiming timing, string terms)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        try { await procurementService.UpdateDraftPaymentPlanAsync(id, version, timing, terms, actor); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePurchaseContracts")]
    public async Task<IActionResult> SubmitSavedConfirmation(Guid id, long version, string? procurementAssigneeId)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        try
        {
            if (!ModelState.IsValid) throw new InvalidOperationException("请提供有效的合同版本。");
            await procurementService.SubmitContractConfirmationAsync(id, version, actor, procurementAssigneeId: procurementAssigneeId);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { ModelState.AddModelError(string.Empty, "合同已发生变化，请刷新核对后重试。"); }
        catch (InvalidOperationException exception) { ModelState.AddModelError(string.Empty, PaymentPlanError(exception.Message)); }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        { ModelState.AddModelError(string.Empty, "签署原件无法读取，请核对原件。"); }
        dbContext.ChangeTracker.Clear();
        var result = await RenderDetailsAsync(id);
        if (result is ViewResult view) view.ViewName = "Details";
        return result;
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePurchaseContracts")]
    public async Task<IActionResult> SubmitConfirmation(Guid id, ContractPaymentPlanInput plan, string? procurementAssigneeId)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        if (!ModelState.IsValid || plan.Stages.Count is < 1 or > 20 ||
            plan.Stages.Select((stage, index) => Request.Form[$"stages[{index}].RequiresInvoiceBeforePayment"].ToString())
                .Any(value => value is not ("true" or "false")))
        {
            ModelState.AddModelError(string.Empty, "请检查付款类型、条款及节点金额，并明确选择每个节点的发票要求。");
        }
        if (ModelState.IsValid)
        {
            try
            {
                await procurementService.SubmitContractConfirmationAsync(id, plan.Version, actor,
                    timing: plan.Timing, terms: plan.Terms, stages: plan.Stages, procurementAssigneeId: procurementAssigneeId);
                return RedirectToAction(nameof(Details), new { id });
            }
            catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
            catch (DbUpdateConcurrencyException) { ModelState.AddModelError(string.Empty, "合同已发生变化，本次未保存或提交。请刷新核对后重试。"); }
            catch (InvalidOperationException exception) { ModelState.AddModelError(string.Empty, PaymentPlanError(exception.Message)); }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            { ModelState.AddModelError(string.Empty, "签署原件无法读取或路径无效，本次未保存或提交，请重新上传原件后重试。"); }
        }
        // Reload persisted facts without allowing failed tracked mutations into the next request.
        dbContext.ChangeTracker.Clear();
        var result = await RenderDetailsAsync(id, plan);
        if (result is ViewResult view) view.ViewName = "Details";
        return result;
    }

    private static string PaymentPlanError(string message) => message switch
    {
        "Select an independent procurement approver." => "请选择独立于项目经理和创建人的采购审批人。",
        "Only an unsubmitted draft can be submitted for procurement approval." => "仅未提交的草稿可编辑并提交确认。",
        "Attach the signed contract original before procurement approval." => "请先上传并关联已签署的合同原件，再提交确认。",
        "The signed original is missing or changed." or "Signed original integrity check failed." => "签署原件缺失或完整性校验失败，本次未提交。请重新上传原件并选择原附件类别；仅内容完全一致的原件可恢复缺失文件。",
        "Structured payment timing contradicts the before-delivery contract terms." => "付款顺序与原文中的先付款后发货约定冲突，请核对。",
        "Enter 1–20 stages matching the plan type, with triggers and explicit invoice requirements." => "请填写 1–20 个符合付款类型的节点、触发条件及发票要求；分期须包含发货前和验收后节点。",
        "Percentage stages must total exactly 100%; do not mix fixed amounts or allocation modes." => "比例节点合计必须为 100%，不能混用固定金额或分配政策。",
        "Fixed stages must total the contract amount in its currency, with unique triggers and one explicit partial-order allocation policy; do not mix percentages." => "固定金额合计须等于合同金额，币种须一致、触发条件须唯一，且须明确选择相同的部分订单分配政策。",
        _ => message.Any(character => character >= 0x4e00 && character <= 0x9fff) ? message : "付款计划验证失败，请核对节点金额、币种精度、付款顺序及原文后重试。"
    };

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ClaimDuty(Guid id, long version)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        try { await procurementService.ClaimContractDutyAsync(id, version, actor); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload."); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(Guid id, long version, bool approve, string reason)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        try { await procurementService.ConfirmContractAsync(id, version, approve, reason, actor); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanManagePurchaseContracts")]
    public IActionResult Activate(Guid id, long version) =>
        BadRequest(financeUiLocalizer.Text("Submit for procurement approval (not payment authorization)"));

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseContracts")]
	public async Task<IActionResult> AddAttachment(Guid id, string storagePath, AttachmentCategory category)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
        if (!ModelState.IsValid || !Enum.IsDefined(category) || string.IsNullOrWhiteSpace(storagePath) || storagePath == "invalidPath")
            return BadRequest("A valid uploaded path and attachment category are required.");
		if (!(await dbContext.PurchaseContracts.AnyAsync((PurchaseContract contract) => contract.Id == id && (int)contract.Status == 0 && contract.ConfirmationAssigneeId == null && (!contract.UsesDutyWorkflow || contract.DutyStage == ProcurementDutyStage.Draft || contract.DutyStage == ProcurementDutyStage.Returned))))
		{
			return NotFound();
		}
		IDbContextTransaction? dbContextTransaction = ((!dbContext.Database.IsRelational()) ? null : (await dbContext.Database.BeginTransactionAsync()));
		IActionResult result;
		await using (IDbContextTransaction? transaction = dbContextTransaction)
		{
			try
			{
                var contract = await dbContext.PurchaseContracts.SingleAsync(item => item.Id == id);
                if (!await PurchaseContractAccess.CanEditAsync(dbContext, contract, user.Id)) return Forbid();
                if (contract.Status != PurchaseContractStatus.Draft || contract.ConfirmationAssigneeId != null)
                    return Conflict("Contract changed; reload.");
                contract.UpdateTime = DateTime.UtcNow;
                var normalizedPath = storagePath.Replace('\\', '/');
                var attachment = await dbContext.Attachments.SingleOrDefaultAsync(item =>
                    item.StorageArea == AttachmentStorageArea.Vault && item.StoragePath == normalizedPath && item.UploadedById == user.Id)
                    ?? await attachmentService.RegisterExistingAsync(storagePath, AttachmentStorageArea.Vault,
                        Path.GetFileName(normalizedPath), "application/octet-stream", user);
				if (!ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName))
					throw new InvalidOperationException("Only PDF, JPG, JPEG, and PNG files are accepted for procurement evidence.");
				AttachmentService attachmentService2 = attachmentService;
				Guid id2 = attachment.Id;
				string ownerId = id.ToString();
				User actor = user;
                var access = await AccessAsync();
                var restored = await attachmentService2.RestoreMissingPurchaseContractEvidenceAsync(id2, id, category, actor, access);
                if (restored == null)
                    await attachmentService2.LinkAsync(id2, AttachmentOwnerType.PurchaseContract, ownerId, category, actor, access);
                await dbContext.SaveChangesAsync();
				if (transaction != null)
				{
					await transaction.CommitAsync();
				}
				result = RedirectToAction("Details", new { id });
			}
			catch (Exception ex) when (((ex is InvalidOperationException || ex is ArgumentException || ex is UnauthorizedAccessException || ex is FileNotFoundException || ex is DbUpdateException) ? 1 : 0) != 0)
			{
				result = BadRequest(ex.Message);
			}
		}
		return result;
	}

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "CanCreatePurchaseContracts")]
    public async Task<IActionResult> RemoveAttachment(Guid id, long linkId, long version, string reason)
    {
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest("A valid version and reason are required.");
        try { await attachmentService.UnlinkDraftPurchaseContractAsync(id, linkId, version, reason, actor, await AccessAsync()); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = AppPermissionNames.CanCorrectLegacyPurchaseContracts)]
	public async Task<IActionResult> ClassifyPaymentTiming(Guid id, long version, Guid attachmentId,
		ContractPaymentTiming timing, string reason)
	{
		var actor = await userManager.GetUserAsync(User);
		if (actor == null) return Unauthorized();
		try
		{
			await procurementService.ClassifyActiveContractPaymentTimingAsync(id, version, timing, reason, attachmentId, actor);
			return RedirectToAction(nameof(Details), new { id });
		}
		catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
		catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload before classifying payment timing."); }
		catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = AppPermissionNames.CanCorrectLegacyPurchaseContracts)]
	public async Task<IActionResult> AmendPaymentTerms(Guid id, long version, Guid attachmentId, string newTerms, string reason)
	{
		var actor = await userManager.GetUserAsync(User);
		if (actor == null) return Unauthorized();
		try
		{
			await procurementService.AmendPaymentTermsAsync(id, version, newTerms, reason, attachmentId, actor);
			return RedirectToAction(nameof(Details), new { id });
		}
		catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
		catch (DbUpdateConcurrencyException) { return Conflict("Contract changed; reload before correcting payment terms."); }
		catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = AppPermissionNames.CanCorrectLegacyPurchaseContracts)]
	public async Task<IActionResult> ClassifyContractAttachment(Guid id, Guid attachmentId, bool confirmedSignedOriginal)
	{
		if (!confirmedSignedOriginal) return BadRequest("Review the original signed contract before classifying its evidence.");
		var actor = await userManager.GetUserAsync(User);
		if (actor == null) return Unauthorized();
		var contract = await dbContext.PurchaseContracts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
		if (contract == null) return NotFound();
		if (await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == id) ||
		    await dbContext.PurchaseContractPaymentMilestones.AnyAsync(item => item.PurchaseContractId == id))
			return Conflict("Contract evidence cannot be reclassified after orders or payment milestones exist.");
		var link = await dbContext.AttachmentLinks.AsNoTracking().Include(item => item.Attachment)
			.SingleOrDefaultAsync(item => item.OwnerType == AttachmentOwnerType.PurchaseContract &&
			    item.OwnerId.ToLower() == id.ToString() && item.AttachmentId == attachmentId &&
			    item.RemovedAt == null && item.Category == AttachmentCategory.General);
		if (link?.Attachment is not { StorageArea: AttachmentStorageArea.Vault, DeletedAt: null } attachment ||
		    attachment.Size <= 0 || attachment.Sha256.Length != 64 || !attachment.Sha256.All(Uri.IsHexDigit) || attachment.ScanStatus == AttachmentScanStatus.Rejected)
			return BadRequest("Only an existing valid private contract attachment can be classified.");
		try
		{
			var physicalPath = storageService.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
			if (!System.IO.File.Exists(physicalPath) || new FileInfo(physicalPath).Length != attachment.Size)
				return BadRequest("The signed contract original is missing or changed; upload and review the correct evidence.");
			await using (var file = System.IO.File.OpenRead(physicalPath))
			{
				var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file));
				if (!string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
					return BadRequest("Contract evidence integrity check failed.");
			}
			await using var transaction = await dbContext.Database.BeginTransactionAsync();
			if (await dbContext.AttachmentLinks.AnyAsync(item => item.OwnerType == AttachmentOwnerType.PurchaseContract &&
			    item.OwnerId.ToLower() == id.ToString() && item.AttachmentId == attachmentId &&
			    item.RemovedAt == null && item.Category == AttachmentCategory.Contract))
				return Conflict("This attachment is already classified as a contract.");
			var classification = new AttachmentLink
			{
				AttachmentId = attachmentId, OwnerType = AttachmentOwnerType.PurchaseContract,
				OwnerId = id.ToString(), Category = AttachmentCategory.Contract,
				CreatedById = actor.Id, CreatedByDisplayName = actor.DisplayName
			};
			dbContext.AttachmentLinks.Add(classification);
			auditService.Append("PurchaseContract", id.ToString(), "SignedOriginalClassified", actor,
				metadata: new { AttachmentId = attachmentId, PreviousCategory = link.Category.ToString(), NewCategory = AttachmentCategory.Contract.ToString(), OriginalLinkId = link.Id });
			outboxService.Enqueue("PurchaseContractSignedOriginalClassified", new { ContractId = id, AttachmentId = attachmentId, ActorId = actor.Id });
			await dbContext.SaveChangesAsync();
			await transaction.CommitAsync();
			return RedirectToAction(nameof(Details), new { id });
		}
		catch (DbUpdateConcurrencyException) { return Conflict("Contract evidence changed; reload before classifying."); }
		catch (IOException) { return BadRequest("Could not verify the original contract file."); }
		catch (ArgumentException) { return BadRequest("Invalid contract evidence path."); }
		catch (DbUpdateException exception) { return BadRequest(exception.Message); }
	}

	[HttpGet]
	public async Task<IActionResult> PreviewAttachment(Guid id, Guid attachmentId)
	{
		var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
		var preview = await attachmentService.GetVerifiedProcurementPreviewAsync(attachmentId,
			AttachmentOwnerType.PurchaseContract, id.ToString(), user, await AccessAsync(), HttpContext.RequestAborted);
		return preview is { } file ? this.VerifiedInlineFile(file.PhysicalPath, file.ContentType, isPrivate: true) : NotFound();
	}

	[HttpGet]
	public async Task<IActionResult> Attachment(Guid id, Guid attachmentId)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			AttachmentService attachmentService2 = attachmentService;
			string ownerId = id.ToString();
			User user2 = user;
			return Redirect(await attachmentService2.GetAuthorizedDownloadUrlAsync(attachmentId, AttachmentOwnerType.PurchaseContract, ownerId, user2, await AccessAsync()));
		}
		catch (Exception ex) when (((ex is KeyNotFoundException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return NotFound();
		}
	}

    private async Task<ContractBudgetSummary> BudgetSummaryAsync(int projectId)
    {
        var summary = await projectFinanceService.GetBudgetSummaryAsync(projectId);
        return new(summary.Budget, summary.Committed, summary.Actual, summary.Available, summary.Controlled);
    }

	private async Task PopulateAsync(PurchaseContractEditorViewModel model)
	{
		model.Projects = await (from item in dbContext.Projects.AsNoTracking()
			where (int)item.Status == 1 && item.ManagerId == userManager.GetUserId(User)
			orderby item.Code
			select item).ToListAsync();
		model.Suppliers = await (from item in dbContext.Suppliers.AsNoTracking()
			where item.IsActive
			orderby item.Code
			select item).ToListAsync();
		model.Companies = await (from item in dbContext.CompanyEntities.AsNoTracking()
			where item.IsActive && item.CanOwnProjects
			orderby item.CompanyName
			select item).ToListAsync();
		bool canViewPrivate = await HasPermissionAsync("CanViewContractHistory");
		model.Archives = await (from item in dbContext.Contracts.AsNoTracking()
			where item.IsPublic || canViewPrivate
			orderby item.Name
			select item).ToListAsync();
        foreach (var project in model.Projects)
        {
            var summary = await projectFinanceService.GetBudgetSummaryAsync(project.Id);
            model.ProjectBudgets[project.Id] = new ContractBudgetSummary(summary.Budget, summary.Committed, summary.Actual, summary.Available, summary.Controlled);
        }
        if (model.ProjectId == 0) model.ProjectId = model.Projects.FirstOrDefault()?.Id ?? 0;
        var selected = model.Projects.SingleOrDefault(item => item.Id == model.ProjectId);
        if (selected != null) { model.BuyerCompanyEntityId = selected.OwningCompanyEntityId ?? 0; model.Currency = selected.Currency; }
		model.CurrencyOptions = await currencyService.GetOptionsAsync();
	}

	private async Task<AttachmentAccessContext> AccessAsync()
	{
		return new AttachmentAccessContext(CanViewAllProjects: false, CanAdministerProjects: false, CanManageCustomers: false, CanApproveRequirements: false, CanApproveExpenseClaims: false, CanExecutePayments: false, CanManageSalesContracts: false, CanApproveInvoiceApplications: false, CanIssueSalesInvoices: false, await HasPermissionAsync("CanManagePurchaseContracts"), await HasPermissionAsync("CanApprovePurchaseOrders"), await HasPermissionAsync("CanAcceptDeliveries"), await HasPermissionAsync("CanViewPayables"), CanCreatePurchaseContracts: await HasPermissionAsync("CanCreatePurchaseContracts"));
	}

	private string UploadUrl(string userId)
	{
		return storageService.GetProcurementEvidenceUploadUrl("business-attachments/" + userId, isVault: true, 20, userId);
	}

	private async Task<bool> HasPermissionAsync(string permission)
	{
		return (await authorizationService.AuthorizeAsync(base.User, permission)).Succeeded;
	}
}
