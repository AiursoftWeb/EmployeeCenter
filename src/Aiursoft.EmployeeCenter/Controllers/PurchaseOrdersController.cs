using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Linq;
using System.Threading.Tasks;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Models.ProcurementViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class PurchaseOrdersController(EmployeeCenterDbContext dbContext, UserManager<User> userManager, IAuthorizationService authorizationService, ProcurementService procurementService, ApprovalCountService approvalCountService, AttachmentService attachmentService, StorageService storageService, CurrencyService currencyService, FinanceUiLocalizer financeUiLocalizer, ProjectFinanceService projectFinanceService, PurchaseOrderInvoiceSummaryService invoiceSummary) : Controller
{
	[HttpGet]
	[RenderInNavBar(NavGroupName = "Career", NavGroupOrder = 1, CascadedLinksGroupName = "Procurement", CascadedLinksIcon = "truck", CascadedLinksOrder = 7, LinkText = "Purchase Orders", LinkOrder = 1)]
	[FinancePageTitle("Purchase Orders")]
	public async Task<IActionResult> Index()
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		bool canApprove = await HasPermissionAsync("CanApprovePurchaseOrders");
		bool canExecuteProcurement = await HasPermissionAsync("CanExecuteProcurement");
		var pendingApprovalOrders = await approvalCountService.GetActionablePurchaseOrderTasks(user.Id, canApprove, canExecuteProcurement)
			.Include(task => task.PurchaseOrder)!.ThenInclude(order => order!.Supplier)
			.Select(task => task.PurchaseOrder!)
			.Distinct()
			.OrderBy(order => order.SubmittedAt).ThenBy(order => order.OrderNo)
			.ToListAsync();
		var deliveryEligibleOrders = await approvalCountService.GetDeliveryAcceptanceEligiblePurchaseOrders(user.Id)
			.Include(order => order.Supplier)
			.Include(order => order.Lines).ThenInclude(line => line.Allocations).ThenInclude(allocation => allocation.CostObject)
			.OrderBy(order => order.ApprovedAt).ThenBy(order => order.OrderNo).ToListAsync();
		var returnedOrders = await approvalCountService.GetReturnedPurchaseOrdersForRequester(user.Id)
			.Include(order => order.Supplier)
			.Select(order => new
			{
				Order = order,
				Reason = order.ApprovalTasks.Where(task => task.Status == PurchaseOrderApprovalTaskStatus.Returned)
					.OrderByDescending(task => task.Attempt)
					.ThenByDescending(task => task.ActedAt ?? task.CreationTime)
					.ThenByDescending(task => task.Id)
					.Select(task => task.Comment).FirstOrDefault()
			})
			.ToListAsync();
		var returnedDeliveryOrders = await approvalCountService.GetReturnedDeliveryAcceptanceOrdersForSubmitter(user.Id)
			.Include(order => order.Supplier)
			.OrderBy(order => order.OrderNo)
			.ToListAsync();
		var deliveryApprovalTasks = await approvalCountService.GetActionableDeliveryAcceptanceTasks(user.Id, canApprove)
			.Include(task => task.DeliveryAcceptance)!.ThenInclude(acceptance => acceptance!.PurchaseOrder)!.ThenInclude(order => order!.Supplier)
			.OrderBy(task => task.CreationTime).ThenBy(task => task.Id)
			.ToListAsync();
		var deliveryApprovalOrders = deliveryApprovalTasks
			.Select(task => task.DeliveryAcceptance!.PurchaseOrder!)
			.DistinctBy(order => order.Id)
			.OrderBy(order => order.OrderNo)
			.ToList();
		var deliveryApprovalStepByOrderId = deliveryApprovalTasks
			.GroupBy(task => task.DeliveryAcceptance!.PurchaseOrderId)
			.ToDictionary(group => group.Key, group => group.First().StepType);
		var returnedDeliveryOrderIds = returnedDeliveryOrders.Select(order => order.Id).ToHashSet();
		var actionableOrders = pendingApprovalOrders
			.Concat(returnedOrders.Select(item => item.Order))
			.Concat(deliveryEligibleOrders)
			.Concat(returnedDeliveryOrders)
			.Concat(deliveryApprovalOrders)
			.DistinctBy(order => order.Id)
			.OrderBy(order => order.SubmittedAt).ThenBy(order => order.OrderNo).ToList();
		var myOrders = await dbContext.PurchaseOrders.AsNoTracking().Include(order => order.Supplier)
			.Where(order => order.RequestedById == user.Id)
			.OrderByDescending(order => order.CreationTime).ToListAsync();
		var myDeliveryAcceptanceApplications = await dbContext.DeliveryAcceptances.AsNoTracking()
			.Where(acceptance => acceptance.SubmittedById == user.Id &&
				acceptance.Status == DeliveryAcceptanceStatus.ProjectManagerReview)
			.OrderByDescending(acceptance => acceptance.SubmittedAt ?? acceptance.CreationTime)
			.Select(acceptance => new DeliveryAcceptanceApplicationTodo(
				acceptance.PurchaseOrderId, acceptance.PurchaseOrder!.OrderNo, acceptance.PurchaseOrder.Supplier!.LegalName,
				acceptance.Status, acceptance.SubmittedAt ?? acceptance.CreationTime))
			.ToListAsync();
		var approvalHistory = await dbContext.PurchaseOrderApprovalTasks.AsNoTracking()
			.Include(task => task.PurchaseOrder)!.ThenInclude(order => order!.Supplier)
			.Include(task => task.Project)
			.Where(task => task.Status == PurchaseOrderApprovalTaskStatus.Approved ||
			               task.Status == PurchaseOrderApprovalTaskStatus.Returned ||
			               task.Status == PurchaseOrderApprovalTaskStatus.Rejected ||
			               task.Status == PurchaseOrderApprovalTaskStatus.Cancelled)
			.Where(task =>
				(task.StepType == PurchaseOrderApprovalStepType.ProjectManager && (task.AssigneeUserId == user.Id || task.ActedById == user.Id)) ||
				(task.StepType == PurchaseOrderApprovalStepType.Procurement && canExecuteProcurement && task.ActedById == user.Id &&
				 task.RequiredPermission == AppPermissionNames.CanExecuteProcurement) ||
				(task.StepType == PurchaseOrderApprovalStepType.Finance && canApprove && task.ActedById == user.Id &&
				 task.RequiredPermission == "CanApprovePurchaseOrders"))
			.OrderByDescending(task => task.ActedAt ?? task.CreationTime).ThenByDescending(task => task.Id)
			.ToListAsync();
		return this.StackView(new PurchaseOrderIndexViewModel
		{
			ActionableOrders = actionableOrders,
			ReturnedOrderReasons = returnedOrders.ToDictionary(item => item.Order.Id, item => item.Reason),
			DeliveryEligibleOrderIds = deliveryEligibleOrders.Select(order => order.Id).ToHashSet(),
			ReturnedDeliveryOrderIds = returnedDeliveryOrderIds,
			DeliveryApprovalStepByOrderId = deliveryApprovalStepByOrderId,
			MyOrders = myOrders,
			ApprovalHistory = approvalHistory,
			MyDeliveryAcceptanceApplications = myDeliveryAcceptanceApplications
		});
	}

	[HttpGet]
	[Authorize(Policy = "CanCreatePurchaseOrders")]
	[FinancePageTitle("Create Purchase Order")]
	public async Task<IActionResult> Create(Guid? purchaseContractId)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		PurchaseOrderEditorViewModel model = new PurchaseOrderEditorViewModel();
        if (purchaseContractId.HasValue)
        {
            var contract = await dbContext.PurchaseContracts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == purchaseContractId && c.Status == PurchaseContractStatus.Active);
            if (contract == null || (contract.UsesDutyWorkflow && !await PurchaseContractAccess.ReadableDutyContracts(dbContext, user.Id).AnyAsync(c => c.Id == contract.Id))) return NotFound();
            model.PurchaseContractId = contract.Id;
            model.BuyerCompanyEntityId = contract.BuyerCompanyEntityId;
            model.SupplierId = contract.SupplierId;
            model.Currency = contract.Currency;
        }
		await PopulateEditorAsync(model, user.Id);
		return this.StackView(model);
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseOrders")]
	[FinancePageTitle("Create Purchase Order")]
	public async Task<IActionResult> Create(PurchaseOrderEditorViewModel model)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		if (!base.ModelState.IsValid)
		{
			await PopulateEditorAsync(model, user.Id);
			return this.StackView(model);
		}
		try
		{
			return RedirectToAction("Details", new
			{
				id = (await procurementService.CreateOrderDraftAsync(model.BuyerCompanyEntityId, model.SupplierId, model.PurchaseContractId, model.Currency, model.Purpose, user)).Id
			});
		}
		catch (UnauthorizedAccessException)
		{
			return NotFound();
		}
		catch (Exception ex2) when (((ex2 is InvalidOperationException || ex2 is DbUpdateException) ? 1 : 0) != 0)
		{
			base.ModelState.AddModelError(string.Empty, ex2.Message);
			await PopulateEditorAsync(model, user.Id);
			return this.StackView(model);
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
		bool canApprove = await HasPermissionAsync("CanApprovePurchaseOrders");
		bool canExecuteProcurement = await HasPermissionAsync("CanExecuteProcurement");
		PurchaseOrder? order = await dbContext.PurchaseOrders.AsNoTracking().Include((PurchaseOrder item) => item.Supplier).Include((PurchaseOrder item) => item.PurchaseContract)
			.Include((PurchaseOrder item) => item.Lines)
			.ThenInclude((PurchaseOrderLine line) => line.Allocations)
			.ThenInclude((PurchaseOrderAllocation allocation) => allocation.CostObject)
			.ThenInclude((CostObject? costObject) => costObject!.Project)
			.Include((PurchaseOrder item) => item.ApprovalTasks)
			.ThenInclude((PurchaseOrderApprovalTask task) => task.Project)
			.Include((PurchaseOrder item) => item.Acceptances)
			.ThenInclude((DeliveryAcceptance item) => item.Payable)
			.Include((PurchaseOrder item) => item.Acceptances)
			.ThenInclude((DeliveryAcceptance item) => item.Lines)
			.Include((PurchaseOrder item) => item.Acceptances)
			.ThenInclude((DeliveryAcceptance item) => item.ApprovalTasks)
			.SingleOrDefaultAsync((PurchaseOrder item) => item.Id == id);
		if (order == null)
		{
			return NotFound();
		}
		var orderProjectIds = order.Lines.SelectMany(line => line.Allocations)
			.Select(allocation => allocation.CostObject?.ProjectId).Where(projectId => projectId.HasValue)
			.Select(projectId => projectId!.Value).Distinct().ToArray();
		var isMemberOfAllOrderProjects = orderProjectIds.Length > 0 &&
			await dbContext.Projects.AsNoTracking().CountAsync(project => orderProjectIds.Contains(project.Id) && project.Status == ProjectStatus.Active &&
				(project.CreatedById == user.Id || project.ManagerId == user.Id || project.Members.Any(member => member.UserId == user.Id && member.IsActive))) == orderProjectIds.Length;
		var isDeliveryApplicantForAllOrderProjects = orderProjectIds.Length > 0 &&
			await dbContext.Projects.AsNoTracking().CountAsync(project => orderProjectIds.Contains(project.Id) && project.Status == ProjectStatus.Active &&
				project.Members.Any(member => member.UserId == user.Id && member.IsActive)) == orderProjectIds.Length;
		var managesAnyOrderProject = orderProjectIds.Length > 0 && await dbContext.Projects.AsNoTracking()
			.AnyAsync(project => orderProjectIds.Contains(project.Id) && project.ManagerId == user.Id);
		PurchaseOrderApprovalTask? currentTask = (from task in order.ApprovalTasks
			where task.Status == PurchaseOrderApprovalTaskStatus.Pending &&
				((task.StepType == PurchaseOrderApprovalStepType.ProjectManager && task.AssigneeUserId == user.Id) ||
				 (task.StepType == PurchaseOrderApprovalStepType.Procurement && canExecuteProcurement && task.RequiredPermission == AppPermissionNames.CanExecuteProcurement) ||
				 (task.StepType == PurchaseOrderApprovalStepType.Finance && canApprove && task.RequiredPermission == AppPermissionNames.CanApprovePurchaseOrders))
			orderby task.Sequence
			select task).FirstOrDefault();
		var nextApprovalTask = order.ApprovalTasks
			.Where(task => task.Status == PurchaseOrderApprovalTaskStatus.Pending)
			.OrderBy(task => task.Attempt).ThenBy(task => task.Sequence)
			.FirstOrDefault();
		bool history = order.ApprovalTasks.Any((PurchaseOrderApprovalTask task) => task.AssigneeUserId == user.Id || task.ActedById == user.Id);
		bool flag = canApprove;
		bool flag2 = flag;
		if (flag2)
		{
			PurchaseOrderBusinessStatus businessStatus = order.BusinessStatus;
			bool flag3 = (uint)(businessStatus - 2) <= 3u;
			flag2 = flag3;
		}
		bool financeCanRead = flag2;
		bool acceptanceCanRead = isMemberOfAllOrderProjects;
		bool memberOnlyDeliveryView = acceptanceCanRead && !financeCanRead && currentTask == null && !history && order.RequestedById != user.Id;
		var deliveryTasks = order.Acceptances.SelectMany(acceptance => acceptance.ApprovalTasks).ToList();
		var currentDeliveryTask = deliveryTasks.Where(task => task.Status == DeliveryAcceptanceApprovalTaskStatus.Pending &&
			((task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager && task.AssigneeUserId == user.Id) ||
			 (task.StepType == DeliveryAcceptanceApprovalStepType.Finance && canApprove && task.RequiredPermission == "CanApprovePurchaseOrders")))
			.OrderBy(task => task.Sequence).FirstOrDefault();
		var visibleDeliveryAcceptanceIds = order.Acceptances
			.Where(acceptance => !memberOnlyDeliveryView || acceptance.SubmittedById == user.Id || acceptance.Id == currentDeliveryTask?.DeliveryAcceptanceId)
			.Select(acceptance => acceptance.Id)
			.ToHashSet();
		if (order.RequestedById != user.Id && currentTask == null && !history && !financeCanRead && !acceptanceCanRead)
		{
			return NotFound();
		}
		bool flag6 = order.RequestedById == user.Id;
		bool flag7 = flag6;
		if (flag7)
		{
			PurchaseOrderBusinessStatus businessStatus = order.BusinessStatus;
			bool flag3 = ((businessStatus == PurchaseOrderBusinessStatus.Draft || businessStatus == PurchaseOrderBusinessStatus.Returned) ? true : false);
			flag7 = flag3;
		}
		bool canEdit = flag7;
		List<string> ownerIds = order.Acceptances.Select((DeliveryAcceptance acceptance) => acceptance.Id.ToString()).ToList();
		List<AttachmentLink> links = await (from link in dbContext.AttachmentLinks.AsNoTracking().Include((AttachmentLink link) => link.Attachment)
			where link.RemovedAt == null && (((int)link.OwnerType == 8 && link.OwnerId == ((object)order.Id).ToString()) || ((int)link.OwnerType == 9 && ownerIds.Contains(link.OwnerId)))
			orderby link.Category
			select link).ToListAsync();
		var activeDeliveryClaims = await dbContext.PurchaseOrderDeliveryClaims.AsNoTracking()
			.Where(claim => claim.ReleasedAt == null && order.Lines.Select(line => line.Id).Contains(claim.PurchaseOrderLineId))
			.Select(claim => new { claim.PurchaseOrderLineId, claim.HeldDeliveryAcceptanceId, claim.ClaimedById, claim.ClaimedByDisplayName })
			.ToListAsync();
		var activeDeliveryClaimsByLineId = activeDeliveryClaims.ToDictionary(
			claim => claim.PurchaseOrderLineId,
			claim => new DeliveryAcceptanceLineClaimDisplay(claim.HeldDeliveryAcceptanceId, claim.ClaimedById, claim.ClaimedByDisplayName));
		var physicallyConfirmedQuantities = order.Acceptances
			.Where(acceptance => acceptance.Status is DeliveryAcceptanceStatus.ProjectManagerApproved or DeliveryAcceptanceStatus.FinanceReview or DeliveryAcceptanceStatus.Approved)
			.SelectMany(acceptance => acceptance.Lines).GroupBy(line => line.PurchaseOrderLineId)
			.ToDictionary(group => group.Key, group => group.Sum(line => line.ReceivedQuantity));
		var canAcceptNow = order.BusinessStatus is PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted &&
			isDeliveryApplicantForAllOrderProjects && !managesAnyOrderProject &&
			order.Lines.Any(line => line.Quantity > physicallyConfirmedQuantities.GetValueOrDefault(line.Id) && !activeDeliveryClaimsByLineId.ContainsKey(line.Id));
		var costObjects = canEdit ? await AccessibleCostObjectsAsync(user.Id) : [];
		var projectIds = order.Lines.SelectMany(line => line.Allocations)
			.Select(allocation => allocation.CostObject?.ProjectId)
			.Concat(costObjects.Select(costObject => costObject.ProjectId))
			.Where(projectId => projectId.HasValue).Select(projectId => projectId!.Value).Distinct().ToArray();
		var availableBudgetByProjectId = new Dictionary<int, decimal>();
		var budgetValidation = new List<PurchaseOrderBudgetValidationLine>();
		if (!memberOnlyDeliveryView)
		{
			var allocationsByProject = order.Lines.SelectMany(line => line.Allocations)
				.GroupBy(allocation => allocation.CostObject!.ProjectId!.Value).ToDictionary(group => group.Key);
			var budgetAlreadyIncludesOrder = order.BusinessStatus is PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted;
			foreach (var projectId in projectIds.Order())
			{
				var allocations = allocationsByProject.GetValueOrDefault(projectId);
				var project = allocations?.First().CostObject!.Project;
				var budget = await projectFinanceService.GetBudgetSummaryAsync(projectId);
				var arrangementCredit = budget.Controlled && !budgetAlreadyIncludesOrder
					? await projectFinanceService.GetPurchaseOrderArrangementCreditAsync(order.PurchaseContractId, projectId) : 0;
				var allocated = allocations?.Sum(allocation => allocation.Amount) ?? 0;
				var preview = new PurchaseOrderBudgetValidationLine(projectId, project?.Code ?? string.Empty,
					project?.Name ?? string.Empty, budget.Budget, budget.Committed, budget.Actual,
					budget.Available, allocated, budget.Controlled, budgetAlreadyIncludesOrder, arrangementCredit);
				if (canEdit && budget.Controlled) availableBudgetByProjectId[projectId] = preview.AvailableToAdd;
				if (project != null) budgetValidation.Add(preview);
			}
		}
		var paymentMilestones = !memberOnlyDeliveryView && order.PurchaseContractId.HasValue
			? await dbContext.PurchaseContractPaymentMilestones.AsNoTracking().Where(item => item.PurchaseOrderId == order.Id)
				.OrderBy(item => item.DueDate).ToListAsync()
			: [];
		return this.StackView(new PurchaseOrderDetailsViewModel
		{
			InvoiceSummary = !memberOnlyDeliveryView && order.BusinessStatus is
                (PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted)
                ? await invoiceSummary.GetAsync(order, user.Id, canExecuteProcurement, await HasPermissionAsync(AppPermissionNames.CanRegisterSupplierInvoices)) : null,
            Order = order, CurrentTask = currentTask, NextApprovalTask = nextApprovalTask, CanEdit = canEdit,
			PaymentMilestones = paymentMilestones,
			CanConfigurePaymentMilestones = !memberOnlyDeliveryView && order.PurchaseContractId.HasValue &&
				await HasPermissionAsync(AppPermissionNames.CanManagePurchaseContracts) && order.BusinessStatus is not
				(PurchaseOrderBusinessStatus.Draft or PurchaseOrderBusinessStatus.Returned or PurchaseOrderBusinessStatus.Rejected or PurchaseOrderBusinessStatus.Cancelled),
			HidePurchaseOrderApprovalHistory = memberOnlyDeliveryView,
			CanCancel = false,
			CanAccept = canAcceptNow, DeliveryAcceptanceTasks = deliveryTasks, CurrentDeliveryAcceptanceTask = currentDeliveryTask,
			ActiveDeliveryClaimsByLineId = activeDeliveryClaimsByLineId,
			CostObjects = costObjects, AvailableBudgetByProjectId = memberOnlyDeliveryView ? new Dictionary<int, decimal>() : availableBudgetByProjectId, BudgetValidation = memberOnlyDeliveryView ? [] : budgetValidation, HideFinancialDetails = memberOnlyDeliveryView,
			Attachments = memberOnlyDeliveryView ? [] : links.Where(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder).ToList(),
			AcceptanceAttachments = order.Acceptances.Where(acceptance => visibleDeliveryAcceptanceIds.Contains(acceptance.Id)).ToDictionary(acceptance => acceptance.Id, acceptance => (IReadOnlyList<AttachmentLink>)links.Where(link => link.OwnerType == AttachmentOwnerType.DeliveryAcceptance && link.OwnerId == acceptance.Id.ToString()).ToList()),
			AttachmentUploadUrl = canEdit || canAcceptNow || order.Acceptances.Any(item => item.SubmittedById == user.Id && item.Status is DeliveryAcceptanceStatus.Draft or DeliveryAcceptanceStatus.Returned) ? UploadUrl(user.Id) : null, PageTitle = order.OrderNo
		});
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseOrders")]
	public async Task<IActionResult> DeleteDraft(Guid id)
	{
		var user = await userManager.GetUserAsync(User);
		if (user == null) return Unauthorized();
		try
		{
			await procurementService.DeleteUnsubmittedOrderDraftAsync(id, user);
			return RedirectToAction(nameof(Index));
		}
		catch (KeyNotFoundException)
		{
			return NotFound();
		}
		catch (InvalidOperationException exception)
		{
			return BadRequest(exception.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseOrders")]
	public async Task<IActionResult> AddLine(Guid id, PurchaseOrderLineViewModel model)
	{
		if (!base.ModelState.IsValid)
		{
			return RedirectOrderError(id, "Enter a valid purchase order line.");
		}
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			var unit = model.Unit == "Other" ? model.OtherUnit?.Trim() : model.Unit;
			if (string.IsNullOrWhiteSpace(unit))
				return RedirectOrderError(id, "Enter a unit.");
			decimal amount = decimal.Round(model.Quantity * model.UnitPrice, 4, MidpointRounding.AwayFromZero);
			await procurementService.AddOrderLineAsync(id, model.Description, unit, model.Quantity, model.UnitPrice, true, new Dictionary<int, decimal> { [model.CostObjectId] = amount }, user);
			return RedirectToAction("Details", new { id });
		}
		catch (Exception ex) when (((ex is KeyNotFoundException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return NotFound();
		}
		catch (Exception ex2) when (((ex2 is InvalidOperationException || ex2 is DbUpdateException) ? 1 : 0) != 0)
		{
			return RedirectOrderError(id, ex2.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseOrders")]
	public async Task<IActionResult> DeleteLine(Guid id, long lineId)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			await procurementService.DeleteOrderLineAsync(id, lineId, user);
			return RedirectToAction("Details", new { id });
		}
		catch (Exception ex) when (((ex is KeyNotFoundException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict(financeUiLocalizer.Text("The purchase order line changed concurrently."));
		}
		catch (InvalidOperationException ex3)
		{
			return BadRequest(ex3.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanCreatePurchaseOrders")]
	public async Task<IActionResult> Submit(Guid id, long version)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			await procurementService.SubmitOrderAsync(id, version, user);
			return RedirectToAction("Details", new { id });
		}
		catch (Exception ex) when (((ex is KeyNotFoundException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict(financeUiLocalizer.Text("The purchase order, contract, or budget changed concurrently."));
		}
		catch (InvalidOperationException ex3)
		{
			return BadRequest(ex3.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	public async Task<IActionResult> Act(PurchaseOrderActionViewModel model)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		var canApproveFinance = await HasPermissionAsync("CanApprovePurchaseOrders");
		var canExecuteProcurement = await HasPermissionAsync("CanExecuteProcurement");
		if (!base.ModelState.IsValid)
		{
			return await RedirectApprovalErrorAsync(model.TaskId, user, canApproveFinance, canExecuteProcurement, "Enter a valid purchase approval action.");
		}
		try
		{
			await procurementService.ActOnOrderAsync(
				model.TaskId,
				model.Action,
				model.Comment,
				user,
				canApproveFinance,
				model.PermanentRejectConfirmed,
				canExecuteProcurement);
			return RedirectToAction("Index");
		}
		catch (Exception ex) when (((ex is KeyNotFoundException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return await RedirectApprovalErrorAsync(model.TaskId, user, canApproveFinance, canExecuteProcurement, "The purchase order or budget changed concurrently.");
		}
		catch (InvalidOperationException exception)
		{
			return await RedirectApprovalErrorAsync(model.TaskId, user, canApproveFinance, canExecuteProcurement, exception.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	public async Task<IActionResult> SubmitAcceptanceApplication(DeliveryAcceptanceApplicationViewModel model)
	{
		var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
		if (!ModelState.IsValid) return RedirectOrderError(model.PurchaseOrderId, "Enter a valid delivery acceptance.");
		try
		{
			var receivedLineQuantities = model.Lines
				.Where(line => line.ReceivedQuantity > 0)
				.GroupBy(line => line.PurchaseOrderLineId)
				.ToDictionary(group => group.Key, group => group.Sum(line => line.ReceivedQuantity));
			if (receivedLineQuantities.Count == 0)
				return RedirectOrderError(model.PurchaseOrderId, "Enter a received quantity for at least one product.");
			var acceptance = await procurementService.SubmitDeliveryAcceptanceApplicationAsync(model.PurchaseOrderId,
				receivedLineQuantities, model.AcceptedAt, model.Note,
				model.IsCompleteReceiptDeclared!.Value, model.ReceiptPhotoStoragePath, model.DeliveryNoteStoragePath, user, await AccessAsync());
			return RedirectToAction("Details", new { id = acceptance.PurchaseOrderId });
		}
		catch (KeyNotFoundException) { return NotFound(); }
		catch (UnauthorizedAccessException) { return NotFound(); }
		catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or ArgumentException or FileNotFoundException) { return RedirectOrderError(model.PurchaseOrderId, ex.Message); }
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	public async Task<IActionResult> SubmitAcceptance(Guid id, Guid acceptanceId)
	{
		var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
		try { await procurementService.SubmitDeliveryAcceptanceAsync(acceptanceId, user); return RedirectToAction("Details", new { id }); }
		catch (KeyNotFoundException) { return NotFound(); }
		catch (UnauthorizedAccessException) { return NotFound(); }
		catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException) { return BadRequest(ex.Message); }
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	public async Task<IActionResult> ActAcceptance(DeliveryAcceptanceActionViewModel model)
	{
		if (!ModelState.IsValid) return BadRequest(financeUiLocalizer.Text("Enter a valid delivery acceptance approval action."));
		var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
		try
		{
			await procurementService.ActOnDeliveryAcceptanceAsync(model.TaskId, model.Action, model.Comment, user, await HasPermissionAsync("CanApprovePurchaseOrders"));
			var orderId = await dbContext.DeliveryAcceptanceApprovalTasks.Where(task => task.Id == model.TaskId).Select(task => task.DeliveryAcceptance!.PurchaseOrderId).SingleAsync();
			return RedirectToAction("Details", new { id = orderId });
		}
		catch (KeyNotFoundException) { return NotFound(); }
		catch (UnauthorizedAccessException) { return NotFound(); }
		catch (DbUpdateConcurrencyException) { return Conflict(financeUiLocalizer.Text("The purchase order acceptance balance changed concurrently.")); }
		catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException) { return BadRequest(ex.Message); }
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	public async Task<IActionResult> AddAttachment(Guid id, string storagePath, AttachmentCategory category)
	{
		if (category == AttachmentCategory.Invoice) return BadRequest("Supplier invoices require independent AP registration.");
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		if (!(await dbContext.PurchaseOrders.AnyAsync((PurchaseOrder order) => order.Id == id && order.RequestedById == user.Id && ((int)order.BusinessStatus == 0 || (int)order.BusinessStatus == 6))))
		{
			return NotFound();
		}
		IDbContextTransaction? dbContextTransaction = ((!dbContext.Database.IsRelational()) ? null : (await dbContext.Database.BeginTransactionAsync()));
		IActionResult result;
		await using (IDbContextTransaction? transaction = dbContextTransaction)
		{
			try
			{
				if (string.IsNullOrWhiteSpace(storagePath) || !ProcurementEvidenceFilePolicy.IsAllowedFileName(Path.GetFileName(storagePath.Replace('\\', '/'))))
					throw new InvalidOperationException("Only PDF, JPG, JPEG, and PNG files are accepted for procurement evidence.");
				var existing = await dbContext.Attachments.SingleOrDefaultAsync(item =>
					item.StorageArea == AttachmentStorageArea.Vault && item.StoragePath == storagePath);
				if (existing != null)
				{
					if (existing.UploadedById != user.Id || existing.DeletedAt != null || existing.ScanStatus == AttachmentScanStatus.Rejected)
						return BadRequest("This file is unavailable; upload an authorized file under your own account.");
					var file = storageService.GetFilePhysicalPath(storagePath, isVault: true);
					if (!System.IO.File.Exists(file) || new FileInfo(file).Length != existing.Size)
						return BadRequest("The previously registered file changed. Upload the original again.");
					await using var stream = System.IO.File.OpenRead(file);
					if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream)), existing.Sha256, StringComparison.OrdinalIgnoreCase))
						return BadRequest("The previously registered file failed its integrity check.");
					if (await dbContext.AttachmentLinks.AnyAsync(link => link.AttachmentId == existing.Id &&
						link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.OwnerId.ToLower() == id.ToString() &&
						link.RemovedAt == null && link.Category == category))
					{
					TempData["PurchaseOrderAttachmentNotice"] = $"{existing.OriginalFileName} is already attached to this order; no duplicate was added.";
					return RedirectToAction(nameof(Details), new { id });
					}
				}
				var attachment = existing ?? await attachmentService.RegisterExistingAsync(storagePath, AttachmentStorageArea.Vault,
					Path.GetFileName(storagePath.Replace('\\', '/')), "application/octet-stream", user);
				await attachmentService.LinkAsync(attachment.Id, AttachmentOwnerType.PurchaseOrder, id.ToString(), category, user, await AccessAsync());
				TempData["PurchaseOrderAttachmentNotice"] = $"{attachment.OriginalFileName} has been attached to this order.";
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

	[HttpPost]
	[ValidateAntiForgeryToken]
	public async Task<IActionResult> AddAcceptanceAttachment(Guid id, Guid acceptanceId, string storagePath, AttachmentCategory category)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		if (!(await dbContext.DeliveryAcceptances.AnyAsync((DeliveryAcceptance item) => item.Id == acceptanceId && item.PurchaseOrderId == id && item.SubmittedById == user.Id && (item.Status == DeliveryAcceptanceStatus.Draft || item.Status == DeliveryAcceptanceStatus.Returned))))
		{
			return NotFound();
		}
		IDbContextTransaction? dbContextTransaction = ((!dbContext.Database.IsRelational()) ? null : (await dbContext.Database.BeginTransactionAsync()));
		IActionResult result;
		await using (IDbContextTransaction? transaction = dbContextTransaction)
		{
			try
			{
				Attachment attachment = await attachmentService.RegisterExistingAsync(storagePath, AttachmentStorageArea.Vault, Path.GetFileName(storagePath.Replace('\\', '/')), "application/octet-stream", user);
				if (!ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName))
					throw new InvalidOperationException("Only PDF, JPG, JPEG, and PNG files are accepted for procurement evidence.");
				AttachmentService attachmentService2 = attachmentService;
				Guid id2 = attachment.Id;
				string ownerId = acceptanceId.ToString();
				User actor = user;
				await attachmentService2.LinkAsync(id2, AttachmentOwnerType.DeliveryAcceptance, ownerId, category, actor, await AccessAsync());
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

	[HttpGet]
	public async Task<IActionResult> PreviewAttachment(Guid id, Guid attachmentId, AttachmentOwnerType ownerType, Guid? acceptanceId)
	{
		if (ownerType is not (AttachmentOwnerType.PurchaseOrder or AttachmentOwnerType.DeliveryAcceptance)) return NotFound();
		var ownerId = ownerType == AttachmentOwnerType.PurchaseOrder ? id.ToString() : acceptanceId?.ToString();
		if (string.IsNullOrWhiteSpace(ownerId) ||
			(ownerType == AttachmentOwnerType.DeliveryAcceptance && !await dbContext.DeliveryAcceptances.AsNoTracking()
				.AnyAsync(acceptance => acceptance.Id == acceptanceId && acceptance.PurchaseOrderId == id))) return NotFound();
		var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
		var preview = await attachmentService.GetVerifiedProcurementPreviewAsync(attachmentId,
			ownerType, ownerId, user, await AccessAsync(), HttpContext.RequestAborted);
		return preview is { } file ? this.VerifiedInlineFile(file.PhysicalPath, file.ContentType, isPrivate: true) : NotFound();
	}

	[HttpGet]
	public async Task<IActionResult> Attachment(Guid id, Guid attachmentId, AttachmentOwnerType ownerType, Guid? acceptanceId)
	{
		if ((uint)(ownerType - 8) > 1u)
		{
			return NotFound();
		}
		string? ownerId = ((ownerType == AttachmentOwnerType.PurchaseOrder) ? id.ToString() : acceptanceId?.ToString());
		bool flag = ownerId == null;
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ownerType == AttachmentOwnerType.DeliveryAcceptance;
			bool flag4 = flag3;
			if (flag4)
			{
				flag4 = !(await dbContext.DeliveryAcceptances.AnyAsync((DeliveryAcceptance item) => item.Id == acceptanceId && item.PurchaseOrderId == id));
			}
			flag2 = flag4;
		}
		if (flag2)
		{
			return NotFound();
		}
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			AttachmentService attachmentService2 = attachmentService;
			string ownerId2 = ownerId!;
			User user2 = user;
			return Redirect(await attachmentService2.GetAuthorizedDownloadUrlAsync(attachmentId, ownerType, ownerId2, user2, await AccessAsync()));
		}
		catch (Exception ex) when (((ex is KeyNotFoundException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return NotFound();
		}
	}

	private IActionResult RedirectOrderError(Guid orderId, string message)
	{
		TempData["PurchaseOrderError"] = financeUiLocalizer.Text(message);
		return RedirectToAction("Details", new { id = orderId });
	}

	private async Task<IActionResult> RedirectApprovalErrorAsync(
		long taskId,
		User user,
		bool canApproveFinance,
		bool canExecuteProcurement,
		string message)
	{
		if (taskId <= 0) return NotFound();
		var orderId = await dbContext.PurchaseOrderApprovalTasks.AsNoTracking()
			.Where(task => task.Id == taskId &&
				((task.StepType == PurchaseOrderApprovalStepType.ProjectManager && task.AssigneeUserId == user.Id) ||
				 (task.StepType == PurchaseOrderApprovalStepType.Procurement && canExecuteProcurement &&
				  task.RequiredPermission == AppPermissionNames.CanExecuteProcurement) ||
				 (task.StepType == PurchaseOrderApprovalStepType.Finance && canApproveFinance &&
				  task.RequiredPermission == "CanApprovePurchaseOrders")))
			.Select(task => (Guid?)task.PurchaseOrderId)
			.SingleOrDefaultAsync();
		if (!orderId.HasValue) return NotFound();
		TempData["PurchaseOrderError"] = financeUiLocalizer.Text(message);
		return RedirectToAction("Details", new { id = orderId.Value });
	}

	private async Task PopulateEditorAsync(PurchaseOrderEditorViewModel model, string userId)
	{
		model.Companies = await (from item in dbContext.CompanyEntities.AsNoTracking()
			where item.IsActive && item.CanOwnProjects
			orderby item.CompanyName
			select item).ToListAsync();
		model.Suppliers = await (from item in dbContext.Suppliers.AsNoTracking()
			where item.IsActive
			orderby item.Code
			select item).ToListAsync();
		model.Contracts = await (from item in dbContext.PurchaseContracts.AsNoTracking().Include((PurchaseContract item) => item.Supplier).Include((PurchaseContract item) => item.Project)
			where (int)item.Status == 1 && (item.Project!.CreatedById == userId || item.Project!.ManagerId == userId || item.Project!.Members.Any((ProjectMember member) => member.UserId == userId && member.IsActive))
			orderby item.ContractNo
			select item).ToListAsync();
		model.CurrencyOptions = await currencyService.GetOptionsAsync();
	}

	private Task<List<CostObject>> AccessibleCostObjectsAsync(string userId)
	{
		return (from item in dbContext.CostObjects.AsNoTracking().Include((CostObject item) => item.Project)
			where item.IsActive && (int)item.Project!.Status == 1 && (item.Project!.CreatedById == userId || item.Project!.ManagerId == userId || item.Project!.Members.Any((ProjectMember member) => member.UserId == userId && member.IsActive))
			orderby item.Code
			select item).ToListAsync();
	}

	private async Task<AttachmentAccessContext> AccessAsync()
	{
		return new AttachmentAccessContext(CanViewAllProjects: false, CanAdministerProjects: false, CanManageCustomers: false, CanApproveRequirements: false, CanApproveExpenseClaims: false, CanExecutePayments: false, CanManageSalesContracts: false, CanApproveInvoiceApplications: false, CanIssueSalesInvoices: false, CanManagePurchaseContracts: false, await HasPermissionAsync("CanApprovePurchaseOrders"), await HasPermissionAsync("CanAcceptDeliveries"), await HasPermissionAsync("CanViewPayables"), CanExecuteProcurement: await HasPermissionAsync("CanExecuteProcurement"));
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
