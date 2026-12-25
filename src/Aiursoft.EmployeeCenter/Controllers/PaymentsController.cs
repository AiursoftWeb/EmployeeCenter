using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Models.PaymentViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Payments;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class PaymentsController(EmployeeCenterDbContext dbContext, UserManager<User> userManager, IAuthorizationService authorizationService, PaymentService paymentService, ApprovalCountService approvalCountService, CurrencyService currencyService, FinanceUiLocalizer financeUiLocalizer, StorageService storageService, PayablePaymentEntryService payableEntries, PayablePaymentVoucherService payableVouchers) : Controller
{
	[HttpGet]
	[RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Finance", CascadedLinksIcon = "shopping-cart", CascadedLinksOrder = 4, LinkText = "Payments", LinkOrder = 5)]
	[FinancePageTitle("Payments")]
	public async Task<IActionResult> Index([FromQuery] PaymentHistoryQuery history)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		bool canApprove = await HasPermissionAsync("CanApprovePayments");
		bool canExecute = await HasPermissionAsync("CanExecutePayments");
        history.Tab = history.Tab == "history" ? "history" : "tasks";
        var canCreatePayments = await HasPermissionAsync("CanCreatePayments");
        var canRequestSupplierPayment = canCreatePayments && await HasPermissionAsync("CanViewPayables");
        var actionablePaymentIds = approvalCountService.GetActionablePaymentTasks(user.Id, canApprove).Select(task => task.PaymentId);
        if (history.Tab == "tasks")
        {
            var approvalIds = await actionablePaymentIds.Distinct().ToListAsync();
            var executionIds = canExecute
                ? await approvalCountService.GetExecutablePayments(user.Id).Select(p => p.Id).ToListAsync()
                : [];
            var tasks = await dbContext.Payments.AsNoTracking()
                .Where(p => approvalIds.Contains(p.Id) || executionIds.Contains(p.Id) ||
                    (p.RequestedById == user.Id && !p.ExpenseClaimId.HasValue &&
                     (p.BusinessStatus == PaymentBusinessStatus.Draft || p.BusinessStatus == PaymentBusinessStatus.Returned)))
                .Include(p => p.Supplier).Include(p => p.ExpenseClaim)
                .Include(p => p.Settlements).ThenInclude(s => s.Payable).ThenInclude(p => p!.DeliveryAcceptance).ThenInclude(a => a!.PurchaseOrder)
                .OrderBy(p => p.CreationTime).ThenBy(p => p.Id).AsSplitQuery().ToListAsync();
            return this.StackView(new PaymentIndexViewModel
            {
                History = history, TaskPayments = tasks, ApprovalPaymentIds = approvalIds, ExecutionPaymentIds = executionIds,
                CanCreatePayments = canCreatePayments, CanRequestSupplierPayment = canRequestSupplierPayment,
                PendingSupplierPayments = canRequestSupplierPayment
                    ? (await payableEntries.GetAsync()).Where(entry => entry.Eligible).ToList() : []
            });
        }
		var query = (from item in dbContext.Payments.AsNoTracking()
			where item.RequestedById == user.Id || (item.PayeeUserId == user.Id && (int)item.BusinessStatus != 0) || actionablePaymentIds.Contains(item.Id) || item.ApprovalTasks.Any((PaymentApprovalTask task) => task.AssigneeUserId == user.Id || task.ActedById == user.Id) || (canApprove && ((int)item.BusinessStatus == 1 || (int)item.BusinessStatus == 2 || (int)item.BusinessStatus == 4)) || (canExecute && ((int)item.BusinessStatus == 2 || (int)item.BusinessStatus == 3 || (int)item.BusinessStatus == 4 || (int)item.BusinessStatus == 8))
			select item);
        history.Keyword = history.Keyword?.Trim();
        history.PageSize = Math.Clamp(history.PageSize, 1, 100);
        if (history.BusinessStatus.HasValue && !Enum.IsDefined(history.BusinessStatus.Value)) history.BusinessStatus = null;
        if (history.ApprovalStatus.HasValue && !Enum.IsDefined(history.ApprovalStatus.Value)) history.ApprovalStatus = null;
        if (history.ExecutionStatus.HasValue && !Enum.IsDefined(history.ExecutionStatus.Value)) history.ExecutionStatus = null;
        if (!string.IsNullOrEmpty(history.Keyword))
        {
            var keyword = history.Keyword;
            query = query.Where(p => p.PaymentNo.Contains(keyword) || (p.PayeeDisplayName != null && p.PayeeDisplayName.Contains(keyword)) ||
                (p.Supplier != null && p.Supplier.LegalName.Contains(keyword)) ||
                p.Settlements.Any(s => s.Payable != null && s.Payable.DeliveryAcceptance != null &&
                    s.Payable.DeliveryAcceptance.PurchaseOrder != null && s.Payable.DeliveryAcceptance.PurchaseOrder.OrderNo.Contains(keyword)));
        }
        if (history.BusinessStatus.HasValue) query = query.Where(p => p.BusinessStatus == history.BusinessStatus.Value);
        if (history.ApprovalStatus.HasValue) query = query.Where(p => p.ApprovalStatus == history.ApprovalStatus.Value);
        if (history.ExecutionStatus.HasValue) query = query.Where(p => p.ExecutionStatus == history.ExecutionStatus.Value);
        DateTime? from = null, to = null;
        string? dateError = null;
        if (!string.IsNullOrWhiteSpace(history.DateFrom))
        {
            if (DateTime.TryParseExact(history.DateFrom, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed)) from = parsed;
            else dateError = "请输入有效的创建日期（年-月-日）。";
        }
        if (!string.IsNullOrWhiteSpace(history.DateTo))
        {
            if (DateTime.TryParseExact(history.DateTo, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed)) to = parsed;
            else dateError = "请输入有效的创建日期（年-月-日）。";
        }
        if (from.HasValue && to.HasValue && from > to) dateError = "创建日期开始不能晚于结束日期。";
        if (dateError != null) query = query.Where(p => false);
        else
        {
            if (from.HasValue) query = query.Where(p => p.CreationTime >= from.Value);
            if (to.HasValue && to.Value.Date < DateTime.MaxValue.Date)
            {
                var exclusiveEnd = to.Value.AddDays(1);
                query = query.Where(p => p.CreationTime < exclusiveEnd);
            }
        }
        var totalCount = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)history.PageSize));
        history.Page = Math.Clamp(history.Page, 1, totalPages);
        var payments = await query.OrderByDescending(p => p.CreationTime).ThenByDescending(p => p.Id)
            .Skip((history.Page - 1) * history.PageSize).Take(history.PageSize)
            .Include(p => p.ExpenseClaim).Include(p => p.Supplier)
            .Include(p => p.Settlements).ThenInclude(s => s.Payable).ThenInclude(p => p!.DeliveryAcceptance).ThenInclude(a => a!.PurchaseOrder)
            .AsSplitQuery().ToListAsync();
		return this.StackView(new PaymentIndexViewModel
		{
			Payments = payments,
            History = history, TotalCount = totalCount, DateError = dateError,
            CanCreatePayments = canCreatePayments,
            CanRequestSupplierPayment = canRequestSupplierPayment,
            PendingSupplierPayments = []
		});
	}

	[HttpGet]
	[Authorize(Policy = "CanCreatePayments")]
	[FinancePageTitle("Direct payment (not supplier payable)")]
	public async Task<IActionResult> Create()
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		DirectPaymentEditorViewModel model = new DirectPaymentEditorViewModel();
		await PopulateAsync(model, user.Id);
		return this.StackView(model);
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePayments")]
	[FinancePageTitle("Direct payment (not supplier payable)")]
	public async Task<IActionResult> Create(DirectPaymentEditorViewModel model)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		if (!base.ModelState.IsValid)
		{
			await PopulateAsync(model, user.Id);
			return this.StackView(model);
		}
		try
		{
			return RedirectToAction("Details", new
			{
				id = (await paymentService.CreateDirectPaymentDraftAsync(model.CompanyEntityId, model.PayeeUserId, model.PayeeDisplayName, model.Amount, model.Currency, model.Description, new Dictionary<int, decimal> { [model.CostObjectId] = model.Amount }, user)).Id
			});
		}
		catch (Exception ex) when (((ex is InvalidOperationException || ex is DbUpdateException) ? 1 : 0) != 0)
		{
			base.ModelState.AddModelError(string.Empty, financeUiLocalizer.Text(ex.Message));
			await PopulateAsync(model, user.Id);
			return this.StackView(model);
		}
	}

	[HttpGet]
	[Authorize(Policy = "CanCreatePayments")]
	[FinancePageTitle("Supplier payable payment")]
	public async Task<IActionResult> CreateForPayable(Guid? payableId)
	{
		if (!(await HasPermissionAsync("CanViewPayables")))
		{
			return Forbid();
		}
        var entries = await payableEntries.GetAsync();
        var selected = payableId.HasValue ? entries.SingleOrDefault(e => e.Payable.Id == payableId.Value) : null;
        if (payableId.HasValue && selected == null) return NotFound();
        var model = new PayablePaymentEditorViewModel
        {
            Entries = entries, Selected = selected, PayableId = payableId ?? Guid.Empty,
            Amount = selected?.AvailableAmount ?? 0
        };
		return this.StackView(model);
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePayments")]
	[FinancePageTitle("Supplier payable payment")]
	public async Task<IActionResult> CreateForPayable(PayablePaymentEditorViewModel model)
	{
		if (!(await HasPermissionAsync("CanViewPayables")))
		{
			return Forbid();
		}
        var entry = (await payableEntries.GetAsync()).SingleOrDefault(e => e.Payable.Id == model.PayableId);
        if (entry == null || !entry.Eligible) return BadRequest(entry?.BlockReason ?? "应付不存在或已结清。");
        if (model.Amount > entry.AvailableAmount) return BadRequest("付款金额超过可用应付余额。");
		if (!base.ModelState.IsValid)
		{
			return BadRequest(financeUiLocalizer.Text("Enter a valid payable payment."));
		}
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			return RedirectToAction("Details", new
			{
				id = (await paymentService.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [model.PayableId] = model.Amount }, user)).Id
			});
		}
		catch (Exception ex) when (((ex is InvalidOperationException || ex is DbUpdateException) ? 1 : 0) != 0)
		{
			return BadRequest(financeUiLocalizer.Text(ex.Message));
		}
	}

	[HttpGet]
	public async Task<IActionResult> Details(Guid id)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		bool canApprove = await HasPermissionAsync("CanApprovePayments");
		bool canExecute = await HasPermissionAsync("CanExecutePayments");
		Payment? payment = await dbContext.Payments.AsNoTracking().Include((Payment item) => item.PayeeUser).Include((Payment item) => item.Supplier)
			.Include((Payment item) => item.EvidenceSubmittedBy)
			.Include((Payment item) => item.ExpenseClaim)
			.Include((Payment item) => item.LedgerTransaction)
			.Include((Payment item) => item.Allocations)
			.ThenInclude((PaymentAllocation item) => item.CostObject)
			.ThenInclude((CostObject? item) => item!.Project)
			.Include((Payment item) => item.ApprovalTasks)
			.ThenInclude((PaymentApprovalTask item) => item.Project)
			.Include((Payment item) => item.Settlements)
			.ThenInclude((PaymentSettlement item) => item.Payable)
			.SingleOrDefaultAsync((Payment item) => item.Id == id);
		if (payment == null)
		{
			return NotFound();
		}
		PaymentApprovalTask? currentTask = (from task in payment.ApprovalTasks
			where task.Status == PaymentApprovalTaskStatus.Pending && ((task.StepType == PaymentApprovalStepType.ProjectManager && task.AssigneeUserId == user.Id) || ((task.StepType == PaymentApprovalStepType.Finance) & canApprove))
			orderby task.Sequence
			select task).FirstOrDefault();
		bool hasHistory = payment.ApprovalTasks.Any((PaymentApprovalTask task) => task.AssigneeUserId == user.Id || task.ActedById == user.Id);
		bool payeeCanRead = payment.PayeeUserId == user.Id && payment.BusinessStatus != PaymentBusinessStatus.Draft;
		bool flag = canApprove;
		bool flag2 = flag;
		if (flag2)
		{
			PaymentBusinessStatus businessStatus = payment.BusinessStatus;
			bool flag3 = (((uint)(businessStatus - 1) <= 1u || businessStatus == PaymentBusinessStatus.Paid) ? true : false);
			flag2 = flag3;
		}
		bool financeCanRead = flag2;
		bool flag4 = canExecute;
		bool flag5 = flag4;
		if (flag5)
		{
			PaymentBusinessStatus businessStatus = payment.BusinessStatus;
			bool flag3 = (((uint)(businessStatus - 2) <= 2u || businessStatus == PaymentBusinessStatus.Failed) ? true : false);
			flag5 = flag3;
		}
		bool executorCanRead = flag5;
		if (payment.RequestedById != user.Id && !payeeCanRead && currentTask == null && !hasHistory && !financeCanRead && !executorCanRead)
		{
			return NotFound();
		}
		bool canExecuteNow = canExecute && await approvalCountService.GetExecutablePayments(user.Id).AnyAsync(item => item.Id == id);
        if (payment.Purpose == PaymentPurpose.PayableSettlement &&
            (string.IsNullOrWhiteSpace(payment.RecipientBankNameSnapshot) || string.IsNullOrWhiteSpace(payment.RecipientAccountNameSnapshot) ||
             string.IsNullOrWhiteSpace(payment.RecipientBankAccountSnapshot)))
        {
            payment.ExecutionException = "供应商付款缺少不可变收款账户快照。请联系财务核实并撤回后重新申请；不得猜测账号或直接执行。";
        }
		if (payment.Purpose == PaymentPurpose.ExpenseClaim && payment.BusinessStatus == PaymentBusinessStatus.Paid &&
		    (string.IsNullOrWhiteSpace(payment.RecipientBankNameSnapshot) ||
		     string.IsNullOrWhiteSpace(payment.RecipientAccountNameSnapshot) ||
		     string.IsNullOrWhiteSpace(payment.RecipientBankAccountSnapshot) ||
		     string.IsNullOrWhiteSpace(payment.RecipientAccountLast4) ||
		     string.IsNullOrWhiteSpace(payment.BankTransferReference) ||
		     string.IsNullOrWhiteSpace(payment.PaymentVoucherPath)))
		{
			payment.EvidenceStatus = PaymentEvidenceStatus.Exception;
			payment.ExecutionException = "Payment information is missing. The historical payment must be corrected using the original bank evidence; do not reconstruct or guess the recipient account.";
		}
		var canSubmit = payment.RequestedById == user.Id && !payment.ExpenseClaimId.HasValue && payment.BusinessStatus is PaymentBusinessStatus.Draft or PaymentBusinessStatus.Returned;
		var sourceAccounts = !canExecuteNow ? [] : await (from item in dbContext.FinanceAccounts.AsNoTracking()
			where item.CompanyEntityId == payment.CompanyEntityId && !item.IsArchived && item.Currency == payment.Currency && item.AccountType == FinanceAccountType.Asset &&
			(payment.Purpose != PaymentPurpose.PayableSettlement || !item.IsSupplierAdvanceAccount)
			orderby item.AccountName select item).ToListAsync();
		var destinationAccounts = !canExecuteNow ? [] : await (from item in dbContext.FinanceAccounts.AsNoTracking()
			where item.CompanyEntityId == payment.CompanyEntityId && !item.IsArchived && item.Currency == payment.Currency && (payment.Purpose == PaymentPurpose.PayableSettlement ? item.AccountType == FinanceAccountType.Liability : item.AccountType == FinanceAccountType.Expense || item.AccountType == FinanceAccountType.Liability)
			orderby item.AccountName select item).ToListAsync();
		return this.StackView(new PaymentDetailsViewModel
		{
			Payment = payment, CurrentTask = currentTask, CanSubmit = canSubmit, CanApproveFinance = canApprove,
			CanExecute = canExecuteNow,
            PayableVoucherUploadUrl = canExecuteNow && payment.Purpose == PaymentPurpose.PayableSettlement
                ? storageService.GetProcurementEvidenceUploadUrl(PayablePaymentVoucherService.Folder(payment.Id, user.Id), subjectUserId: user.Id) : null,
			PaymentVoucherPreviewUrl = IsInlinePreviewableVoucher(payment.PaymentVoucherPath)
				? Url.Action(nameof(PreviewVoucher), new { id = payment.Id })
				: null,
			CanPreviewPaymentVoucher = IsInlinePreviewableVoucher(payment.PaymentVoucherPath),
			EvidenceSubmittedByDisplayName = payment.EvidenceSubmittedBy?.DisplayName,
			CanVerifyHistoricalEvidence = canApprove && payment.Purpose == PaymentPurpose.ExpenseClaim &&
			                              payment.EvidenceStatus == PaymentEvidenceStatus.CorrectionSubmitted,
			SourceAccounts = sourceAccounts, DestinationAccounts = destinationAccounts, PageTitle = payment.PaymentNo
		});
	}

	[HttpGet]
	public async Task<IActionResult> PreviewVoucher(Guid id)
	{
		var user = await userManager.GetUserAsync(User);
		if (user == null) return Unauthorized();
		var canApprove = await HasPermissionAsync("CanApprovePayments");
		var canExecute = await HasPermissionAsync("CanExecutePayments");
		var payment = await dbContext.Payments.AsNoTracking()
			.Include(item => item.ApprovalTasks)
			.SingleOrDefaultAsync(item => item.Id == id);
		if (payment == null || string.IsNullOrWhiteSpace(payment.PaymentVoucherPath)) return NotFound();
		var currentTask = payment.ApprovalTasks.Any(task =>
			task.Status == PaymentApprovalTaskStatus.Pending &&
			((task.StepType == PaymentApprovalStepType.ProjectManager && task.AssigneeUserId == user.Id) ||
			 (task.StepType == PaymentApprovalStepType.Finance && canApprove)));
		var hasHistory = payment.ApprovalTasks.Any(task => task.AssigneeUserId == user.Id || task.ActedById == user.Id);
		var payeeCanRead = payment.PayeeUserId == user.Id && payment.BusinessStatus != PaymentBusinessStatus.Draft;
		var financeCanRead = canApprove && payment.BusinessStatus is PaymentBusinessStatus.Approval or PaymentBusinessStatus.Approved or PaymentBusinessStatus.Paid;
		var executorCanRead = canExecute && payment.BusinessStatus is PaymentBusinessStatus.Approved or PaymentBusinessStatus.Processing or PaymentBusinessStatus.Paid or PaymentBusinessStatus.Failed;
		if (payment.RequestedById != user.Id && !payeeCanRead && !currentTask && !hasHistory && !financeCanRead && !executorCanRead)
			return NotFound();
		if (!IsInlinePreviewableVoucher(payment.PaymentVoucherPath)) return NotFound();
        if (payment.Purpose == PaymentPurpose.PayableSettlement)
        {
            var preview = await payableVouchers.GetPreviewAsync(payment.Id, payment.PaymentVoucherPath, payment.ExecutedById, HttpContext.RequestAborted);
            return preview is { } file ? this.VerifiedInlineFile(file.PhysicalPath, file.ContentType, isPrivate: true) : NotFound();
        }

		string physicalPath;
		try { physicalPath = storageService.GetFilePhysicalPath(payment.PaymentVoucherPath, isVault: true); }
		catch (ArgumentException) { return NotFound(); }
		if (!System.IO.File.Exists(physicalPath)) return NotFound();
		var extension = Path.GetExtension(payment.PaymentVoucherPath);
		if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
		{
			await using var stream = new FileStream(physicalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
			var signature = new byte[5];
			if (await stream.ReadAsync(signature, HttpContext.RequestAborted) != signature.Length || !signature.AsSpan().SequenceEqual("%PDF-"u8))
				return NotFound();
			return this.VerifiedInlineFile(physicalPath, "application/pdf", isPrivate: true);
		}
		return this.VerifiedInlineFile(physicalPath, extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg", isPrivate: true);
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePayments")]
	public async Task<IActionResult> Submit(Guid id, long version)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			if (await (from item in dbContext.Payments
				where item.Id == id && item.RequestedById == user.Id
				select item.Purpose).SingleOrDefaultAsync() != PaymentPurpose.PayableSettlement)
			{
				await paymentService.SubmitDirectPaymentAsync(id, version, user);
			}
			else
			{
				await paymentService.SubmitPayablePaymentAsync(id, version, user);
			}
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict(financeUiLocalizer.Text("The payment or budget changed concurrently."));
		}
		catch (Exception ex3) when (((ex3 is InvalidOperationException || ex3 is DbUpdateException) ? 1 : 0) != 0)
		{
			return BadRequest(financeUiLocalizer.Text(ex3.Message));
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	public async Task<IActionResult> Act(PaymentActionViewModel model)
	{
		if (!base.ModelState.IsValid)
		{
			return BadRequest(financeUiLocalizer.Text("Enter a valid action."));
		}
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			PaymentService paymentService2 = paymentService;
			long taskId = model.TaskId;
			PaymentApprovalTaskStatus action = model.Action;
			string comment = model.Comment;
			User actor = user;
			await paymentService2.ActAsync(taskId, action, comment, actor, await HasPermissionAsync("CanApprovePayments"));
			return RedirectToAction("Index");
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
			return Conflict(financeUiLocalizer.Text("The payment changed concurrently."));
		}
		catch (InvalidOperationException ex4)
		{
			return BadRequest(ex4.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanExecutePayments")]
	public async Task<IActionResult> Execute(Guid id, int sourceAccountId, int destinationAccountId, PaymentExecutionViewModel model)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		if (!base.ModelState.IsValid)
		{
			return BadRequest(financeUiLocalizer.Text("Enter valid execution evidence."));
		}
		try
		{
            var purpose = await dbContext.Payments.Where(p => p.Id == id).Select(p => (PaymentPurpose?)p.Purpose).SingleOrDefaultAsync();
            if (purpose == null) return NotFound();
            if (purpose == PaymentPurpose.PayableSettlement && !model.RecipientVerified)
                return BadRequest(financeUiLocalizer.Text("Confirm the receipt matches the actual payment and the selected account."));
			await paymentService.ExecuteAsync(id, sourceAccountId, destinationAccountId, model.BankTransferReference, model.PaymentVoucherPath, user);
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict(financeUiLocalizer.Text("The payment, budget, or Ledger changed concurrently."));
		}
		catch (Exception ex3) when (((ex3 is InvalidOperationException || ex3 is DbUpdateException) ? 1 : 0) != 0)
		{
			return BadRequest(financeUiLocalizer.Text(ex3.Message));
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanExecutePayments")]
	public async Task<IActionResult> SubmitHistoricalEvidenceCorrection(Guid id, PaymentEvidenceCorrectionViewModel model)
	{
		if (!base.ModelState.IsValid) return BadRequest(financeUiLocalizer.Text("Enter complete historical payment evidence."));
		var user = await userManager.GetUserAsync(User);
		if (user == null) return Unauthorized();
		try
		{
			await paymentService.SubmitHistoricalEvidenceCorrectionAsync(
				id,
				model.RecipientBankName,
				model.RecipientAccountName,
				model.RecipientBankAccount,
				model.BankTransferReference,
				model.PaymentVoucherPath,
				user);
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException) { return NotFound(); }
		catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException)
		{
			return BadRequest(financeUiLocalizer.Text(ex.Message));
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanApprovePayments")]
	public async Task<IActionResult> VerifyHistoricalEvidenceCorrection(Guid id)
	{
		var user = await userManager.GetUserAsync(User);
		if (user == null) return Unauthorized();
		try
		{
			await paymentService.VerifyHistoricalEvidenceCorrectionAsync(id, user);
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException) { return NotFound(); }
		catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException)
		{
			return BadRequest(financeUiLocalizer.Text(ex.Message));
		}
	}

	private static bool IsInlinePreviewableVoucher(string? path) =>
		ProcurementEvidenceFilePolicy.IsInlinePreviewable(path);

	private async Task PopulateAsync(DirectPaymentEditorViewModel model, string userId)
	{
		model.Companies = await (from item in dbContext.CompanyEntities.AsNoTracking()
			where item.IsActive && item.CanOwnProjects
			orderby item.CompanyName
			select item).ToListAsync();
		model.Users = await (from item in userManager.Users.AsNoTracking()
			orderby item.DisplayName
			select item).ToListAsync();
		model.CostObjects = await (from item in dbContext.CostObjects.AsNoTracking().Include((CostObject item) => item.Project)
			where item.IsActive && (int)item.Project!.Status == 1 && (item.Project!.CreatedById == userId || item.Project!.ManagerId == userId || item.Project!.Members.Any((ProjectMember member) => member.UserId == userId && member.IsActive))
			orderby item.Code
			select item).ToListAsync();
		model.CurrencyOptions = await currencyService.GetOptionsAsync();
	}

	private async Task<bool> HasPermissionAsync(string permission)
	{
		return (await authorizationService.AuthorizeAsync(base.User, permission)).Succeeded;
	}
}
