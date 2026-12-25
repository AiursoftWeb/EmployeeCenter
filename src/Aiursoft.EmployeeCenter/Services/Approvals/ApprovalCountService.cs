using System.Text.Json.Serialization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Billing;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

namespace Aiursoft.EmployeeCenter.Services.Approvals;

public sealed record ApprovalAccess(
    bool CanApproveBilling,
    bool CanApproveExpenses,
    bool CanApprovePurchaseOrders,
    bool CanApprovePayments,
    bool CanExecutePayments,
    bool CanApproveRequirements,
    bool CanApproveAnyLeave,
    bool CanApproveLegacyReimbursements,
    bool LegacyReimbursementWritesEnabled,
    bool CanExecuteProcurement = false,
    bool CanManageAssets = false,
    bool CanRegisterSupplierInvoices = false,
    bool CanCreatePayments = false,
    bool CanViewPayables = false);

public sealed record ApprovalCountSnapshot(
    [property: JsonPropertyName("billing"), JsonProperty("billing")] int Billing,
    [property: JsonPropertyName("expenses"), JsonProperty("expenses")] int Expenses,
    [property: JsonPropertyName("purchaseOrders"), JsonProperty("purchaseOrders")] int PurchaseOrders,
    [property: JsonPropertyName("payments"), JsonProperty("payments")] int Payments,
    [property: JsonPropertyName("requirements"), JsonProperty("requirements")] int Requirements,
    [property: JsonPropertyName("leave"), JsonProperty("leave")] int Leave,
    [property: JsonPropertyName("legacyReimbursements"), JsonProperty("legacyReimbursements")] int LegacyReimbursements,
    [property: JsonPropertyName("invoiceConfirmations"), JsonProperty("invoiceConfirmations")] int InvoiceConfirmations,
    [property: JsonPropertyName("purchaseOrderReturns"), JsonProperty("purchaseOrderReturns")] int PurchaseOrderReturns,
    [property: JsonPropertyName("assetCandidates"), JsonProperty("assetCandidates")] int AssetCandidates,
    [property: JsonPropertyName("supplierInvoices"), JsonProperty("supplierInvoices")] int SupplierInvoices,
    [property: JsonPropertyName("supplierPrepayments"), JsonProperty("supplierPrepayments")] int SupplierPrepayments,
    [property: JsonPropertyName("procurementInvoices"), JsonProperty("procurementInvoices")] int ProcurementInvoices,
    [property: JsonPropertyName("purchaseContracts"), JsonProperty("purchaseContracts")] int PurchaseContracts = 0);

public class ApprovalCountService(
    EmployeeCenterDbContext dbContext,
    ApprovalInboxService billingInboxService) : IScopedDependency
{
    public IQueryable<ExpenseApprovalTask> GetActionableExpenseTasks(
        string userId,
        bool canApproveFinance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.ExpenseApprovalTasks.AsNoTracking()
            .Where(task => task.Status == ExpenseApprovalTaskStatus.Pending &&
                ((task.StepType == ExpenseApprovalStepType.ProjectManager && task.AssigneeUserId == userId) ||
                 (task.StepType == ExpenseApprovalStepType.Finance && canApproveFinance &&
                  task.RequiredPermission == AppPermissionNames.CanApproveReimbursement)) &&
                task.ExpenseClaim != null && task.ExpenseClaim.SubmitterId != userId &&
                !task.ExpenseClaim.Items.Any(item => !item.IsDeleted &&
                    item.PaymentMethod != ExpensePaymentSourceCodes.CompanyBankTransfer &&
                    item.PaidById == userId));
    }

    public Task<List<ExpenseApprovalTask>> GetActionableExpenseTasksAsync(
        string userId,
        bool canApproveFinance,
        CancellationToken cancellationToken = default) =>
        GetActionableExpenseTasks(userId, canApproveFinance)
            .Include(task => task.ExpenseClaim)!.ThenInclude(claim => claim!.Submitter)
            .Include(task => task.Project)
            .OrderBy(task => task.CreationTime)
            .ThenBy(task => task.Id)
            .ToListAsync(cancellationToken);

    public Task<List<ExpenseApprovalTask>> GetExpenseApprovalHistoryAsync(
        string userId,
        bool canApproveFinance,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.ExpenseApprovalTasks.AsNoTracking()
            .Include(task => task.ExpenseClaim)!.ThenInclude(claim => claim!.Submitter)
            .Include(task => task.Project)
            .Where(task => (task.Status == ExpenseApprovalTaskStatus.Approved ||
                            task.Status == ExpenseApprovalTaskStatus.Returned ||
                            task.Status == ExpenseApprovalTaskStatus.Rejected ||
                            task.Status == ExpenseApprovalTaskStatus.Cancelled) &&
                ((task.StepType == ExpenseApprovalStepType.ProjectManager && task.AssigneeUserId == userId) ||
                 (task.StepType == ExpenseApprovalStepType.Finance && canApproveFinance &&
                  task.RequiredPermission == AppPermissionNames.CanApproveReimbursement && task.ActedById == userId)) &&
                task.ExpenseClaim != null && task.ExpenseClaim.SubmitterId != userId &&
                !task.ExpenseClaim.Items.Any(item => !item.IsDeleted &&
                    item.PaymentMethod != ExpensePaymentSourceCodes.CompanyBankTransfer &&
                    item.PaidById == userId))
            .OrderByDescending(task => task.ActedAt ?? task.CreationTime)
            .ThenByDescending(task => task.Id)
            .ToListAsync(cancellationToken);
    }

    public IQueryable<SupplierPrepayment> GetActionableAdvanceApprovals(string userId, bool canApproveFinance, bool canExecute)
    {
        var projectApprovals = Procurement.SupplierPrepaymentProjectApproval.Actionable(dbContext, userId);
        var finance = Procurement.PurchaseContractAccess.WithExplicitDuty(dbContext, AppPermissionNames.CanApprovePayments, DateTimeOffset.UtcNow);
        var cashiers = Procurement.PurchaseContractAccess.WithExplicitDuty(dbContext, AppPermissionNames.CanExecutePayments, DateTimeOffset.UtcNow);
        var ap = Procurement.PurchaseContractAccess.WithExplicitDuty(dbContext, AppPermissionNames.CanCreatePayments, DateTimeOffset.UtcNow);
        var payables = Procurement.PurchaseContractAccess.WithExplicitDuty(dbContext, AppPermissionNames.CanViewPayables, DateTimeOffset.UtcNow);
        return dbContext.SupplierPrepayments.AsNoTracking().Where(item =>
            (item.Milestone!.PurchaseContract!.UsesDutyWorkflow && item.Status == SupplierPrepaymentStatus.Rejected && item.RequestedById == userId && item.Milestone.PurchaseContract.AccountsPayableOwnerId == userId && ap.Any(u => u.Id == userId) && payables.Any(u => u.Id == userId)) ||
            projectApprovals.Any(approval => approval.Id == item.Id) ||
            (canApproveFinance && item.Status == SupplierPrepaymentStatus.PendingFinanceApproval &&
             item.RequestedById != userId && item.ProjectApprovedById != userId &&
             (!item.Milestone!.PurchaseContract!.UsesDutyWorkflow || ((item.FinanceOwnerId == null || item.FinanceOwnerId == userId) && finance.Any(u => u.Id == userId)))) ||
            (canExecute && item.Status == SupplierPrepaymentStatus.Approved &&
             item.RequestedById != userId && item.ProjectApprovedById != userId && item.FinanceApprovedById != userId &&
             (!item.Milestone!.PurchaseContract!.UsesDutyWorkflow ||
              ((item.CashierOwnerId == null || item.CashierOwnerId == userId) &&
               item.Milestone.PurchaseContract.CreatedById != userId && item.Milestone.PurchaseContract.ProcurementReviewedById != userId && item.Milestone.PurchaseContract.FinanceReviewedById != userId &&
               cashiers.Any(u => u.Id == userId)))));

    }

    public IQueryable<PurchaseContractPaymentMilestone> GetActionableAdvanceMilestones(string userId)
    {
        var duties = Procurement.PurchaseContractAccess.DutyQueue(dbContext, userId);
        return dbContext.PurchaseContractPaymentMilestones.AsNoTracking().Where(item =>
            item.PaymentTiming != ContractPaymentTiming.AfterAcceptance &&
            !dbContext.SupplierPrepayments.Any(request => request.MilestoneId == item.Id) &&
            item.PurchaseOrder != null && item.PurchaseOrder.ApprovalStatus == PurchaseOrderApprovalStatus.Approved &&
            (item.PurchaseOrder.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
             item.PurchaseOrder.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
             item.PurchaseOrder.BusinessStatus == PurchaseOrderBusinessStatus.Accepted) &&
            item.PurchaseContract != null && item.PurchaseContract.Status == PurchaseContractStatus.Active &&
            (!item.PurchaseContract.UsesDutyWorkflow || (item.PurchaseContract.AccountsPayableOwnerId == userId && duties.Any(c => c.Id == item.PurchaseContractId))) &&
            (item.PurchaseContract.EffectiveUntil == null || item.PurchaseContract.EffectiveUntil >= DateTime.UtcNow.Date) &&
            item.PurchaseContract.Project!.ManagerId != userId && item.PurchaseContract.Project.ManagerId != null);

    }

    public IQueryable<PurchaseContract> GetActionablePurchaseContracts(string userId) =>
        dbContext.PurchaseContracts.AsNoTracking().Where(item => !item.UsesDutyWorkflow && item.Status == PurchaseContractStatus.Draft &&
            ((item.ConfirmationAssigneeId == userId && item.CreatedById != userId && item.ConfirmationSubmittedAt != null &&
               item.Project!.ManagerId != userId && Procurement.PurchaseContractAccess.Reviewers(dbContext).Any(user => user.Id == userId)) ||
             (item.ConfirmationAssigneeId == null && item.CreatedById == userId && item.Project!.ManagerId == userId &&
               Procurement.PurchaseContractAccess.WithPermission(dbContext, AppPermissionNames.CanCreatePurchaseContracts).Any(user => user.Id == userId) && item.ConfirmationReturnReason != null)))
            .Union(Procurement.PurchaseContractAccess.DutyQueue(dbContext, userId))
            .Union(dbContext.PurchaseContracts.Where(item => item.UsesDutyWorkflow && item.Status == PurchaseContractStatus.Draft && item.DutyStage == ProcurementDutyStage.Returned && item.CreatedById == userId && item.Project!.ManagerId == userId));

    public IQueryable<PurchaseOrder> GetReturnedPurchaseOrdersForRequester(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.PurchaseOrders.AsNoTracking().Where(order =>
            order.RequestedById == userId && order.BusinessStatus == PurchaseOrderBusinessStatus.Returned);
    }

    public IQueryable<DeliveryAcceptanceApprovalTask> GetActionableDeliveryAcceptanceTasks(
        string userId,
        bool canApproveFinance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.DeliveryAcceptanceApprovalTasks.AsNoTracking().Where(task =>
            task.Status == DeliveryAcceptanceApprovalTaskStatus.Pending &&
            ((task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager && task.AssigneeUserId == userId) ||
             (task.StepType == DeliveryAcceptanceApprovalStepType.Finance && canApproveFinance &&
              task.RequiredPermission == AppPermissionNames.CanApprovePurchaseOrders)) &&
            task.DeliveryAcceptance != null && task.DeliveryAcceptance.SubmittedById != userId);
    }

    public IQueryable<PurchaseOrder> GetReturnedDeliveryAcceptanceOrdersForSubmitter(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.PurchaseOrders.AsNoTracking().Where(order => order.Acceptances.Any(acceptance =>
            acceptance.SubmittedById == userId && acceptance.Status == DeliveryAcceptanceStatus.Returned));
    }

    public IQueryable<PurchaseOrder> GetDeliveryAcceptanceEligiblePurchaseOrders(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.PurchaseOrders.AsNoTracking().Where(order =>
            (order.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
             order.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted) &&
            !order.Acceptances.Any(acceptance => acceptance.SubmittedById == userId &&
                (acceptance.Status == DeliveryAcceptanceStatus.ProjectManagerReview ||
                 acceptance.Status == DeliveryAcceptanceStatus.Returned)) &&
            order.Lines.Any(line =>
                line.AcceptedAmount < line.GrossAmount &&
                !dbContext.PurchaseOrderDeliveryClaims.Any(claim =>
                    claim.PurchaseOrderLineId == line.Id && claim.ReleasedAt == null) &&
                line.Allocations.All(allocation => allocation.CostObject!.ProjectId.HasValue &&
                    dbContext.Projects.Any(project => project.Id == allocation.CostObject.ProjectId.Value &&
                        project.Status == ProjectStatus.Active &&
                        project.ManagerId != userId &&
                        project.Members.Any(member => member.UserId == userId && member.IsActive)))));
    }

    public IQueryable<PurchaseOrderApprovalTask> GetActionablePurchaseOrderTasks(
        string userId,
        bool canApproveFinance,
        bool canExecuteProcurement)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.PurchaseOrderApprovalTasks.AsNoTracking()
            .Where(task => task.Status == PurchaseOrderApprovalTaskStatus.Pending &&
                ((task.StepType == PurchaseOrderApprovalStepType.ProjectManager && task.AssigneeUserId == userId) ||
                 (task.StepType == PurchaseOrderApprovalStepType.Procurement && canExecuteProcurement &&
                  task.RequiredPermission == AppPermissionNames.CanExecuteProcurement) ||
                 (task.StepType == PurchaseOrderApprovalStepType.Finance && canApproveFinance &&
                  task.RequiredPermission == AppPermissionNames.CanApprovePurchaseOrders)) &&
                task.PurchaseOrder != null && task.PurchaseOrder.RequestedById != userId);
    }

    public IQueryable<PurchaseOrder> GetProcurementInvoiceFollowUpOrders()
    {
        return dbContext.PurchaseOrders.AsNoTracking().Where(order =>
            (order.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
             order.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
             order.BusinessStatus == PurchaseOrderBusinessStatus.Accepted) &&
            dbContext.Payables.Any(payable => payable.DeliveryAcceptance != null &&
                payable.DeliveryAcceptance.PurchaseOrderId == order.Id &&
                payable.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved &&
                payable.Status != PayableStatus.Cancelled) &&
            (dbContext.SupplierInvoices.Where(invoice => invoice.PurchaseOrderId == order.Id &&
                invoice.SupplierId == order.SupplierId && invoice.Currency == order.Currency &&
                !invoice.IsUatSimulation).Sum(invoice => (decimal?)invoice.GrossAmount) ?? 0m) < order.TotalAmount);
    }

    public IQueryable<PurchaseOrder> GetSupplierInvoiceRegistrationOrders(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.PurchaseOrders.AsNoTracking().Where(order =>
            order.RequestedById != userId &&
            dbContext.Payables.Any(payable => payable.DeliveryAcceptance != null &&
                payable.DeliveryAcceptance.PurchaseOrderId == order.Id &&
                payable.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved &&
                payable.Status != PayableStatus.Cancelled) &&
            dbContext.SupplierInvoicePreparations.Any(prepared =>
                prepared.PurchaseOrderId == order.Id && prepared.SupplierId == order.SupplierId &&
                prepared.Currency == order.Currency && prepared.PreparedById != userId &&
                !dbContext.SupplierInvoices.Any(invoice => invoice.AttachmentId == prepared.AttachmentId) &&
                prepared.Attachment != null && prepared.Attachment.StorageArea == AttachmentStorageArea.Vault &&
                prepared.Attachment.DeletedAt == null && prepared.Attachment.ScanStatus != AttachmentScanStatus.Rejected &&
                prepared.Attachment.Size > 0 &&
                dbContext.AttachmentLinks.Any(link => link.AttachmentId == prepared.AttachmentId &&
                    link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.OwnerId.ToLower() == order.Id.ToString().ToLower() &&
                    link.Category == AttachmentCategory.Invoice && link.RemovedAt == null)) &&
            (dbContext.SupplierInvoices.Where(invoice =>
                invoice.PurchaseOrderId == order.Id && invoice.SupplierId == order.SupplierId &&
                invoice.Currency == order.Currency && invoice.RegisteredById != order.RequestedById)
                .Sum(invoice => (decimal?)invoice.GrossAmount) ?? 0m) < order.TotalAmount);
    }

    public IQueryable<Payment> GetExecutablePayments(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.Payments.AsNoTracking().Where(payment =>
            payment.BusinessStatus == PaymentBusinessStatus.Approved &&
            payment.ExecutionStatus == PaymentExecutionStatus.Pending && payment.LedgerTransactionId == null &&
            payment.RequestedById != userId && payment.PayeeUserId != userId &&
            !payment.ApprovalTasks.Any(task => task.ActedById == userId && task.Status == PaymentApprovalTaskStatus.Approved) &&
            (payment.Purpose != PaymentPurpose.PayableSettlement ||
             (!string.IsNullOrWhiteSpace(payment.RecipientBankNameSnapshot) &&
              !string.IsNullOrWhiteSpace(payment.RecipientAccountNameSnapshot) &&
              !string.IsNullOrWhiteSpace(payment.RecipientBankAccountSnapshot))));
    }

    public IQueryable<PaymentApprovalTask> GetActionablePaymentTasks(
        string userId,
        bool canApproveFinance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.PaymentApprovalTasks.AsNoTracking()
            .Where(task => task.Status == PaymentApprovalTaskStatus.Pending &&
                ((task.StepType == PaymentApprovalStepType.ProjectManager && task.AssigneeUserId == userId) ||
                 (task.StepType == PaymentApprovalStepType.Finance && canApproveFinance &&
                  task.RequiredPermission == AppPermissionNames.CanApprovePayments)) &&
                task.Payment != null && task.Payment.RequestedById != userId && task.Payment.PayeeUserId != userId);
    }

    public IQueryable<Requirement> GetActionableRequirements(string userId, bool canApprove)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.Requirements.AsNoTracking()
            .Where(requirement => canApprove && requirement.Status == RequirementStatus.PendingApproval);
    }

    public IQueryable<Reimbursement> GetActionableLegacyReimbursements(
        string userId,
        bool canApprove,
        bool writesEnabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.Reimbursements.AsNoTracking()
            .Where(reimbursement => canApprove && writesEnabled && reimbursement.SubmitterId != userId &&
                (reimbursement.Status == ReimbursementStatus.Applying ||
                 reimbursement.Status == ReimbursementStatus.Acknowledged));
    }

    public IQueryable<LeaveApplication> GetActionableLeaveApplications(
        string userId,
        bool canApproveAny,
        IReadOnlyCollection<string> subordinateUserIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(subordinateUserIds);
        return dbContext.LeaveApplications.AsNoTracking()
            .Where(leave => leave.IsPending && !leave.IsWithdrawn && leave.UserId != userId &&
                (canApproveAny || subordinateUserIds.Contains(leave.UserId)));
    }

    public async Task<HashSet<string>> GetAllSubordinateUserIdsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var hierarchy = await dbContext.Users.AsNoTracking()
            .Select(user => new { user.Id, user.ManagerId })
            .ToListAsync(cancellationToken);
        var reportsByManager = hierarchy
            .Where(user => user.ManagerId != null)
            .ToLookup(user => user.ManagerId!, user => user.Id);
        var result = new HashSet<string>();
        var visited = new HashSet<string> { userId };
        var toProcess = new Queue<string>();
        toProcess.Enqueue(userId);
        while (toProcess.TryDequeue(out var managerId))
        {
            foreach (var reportId in reportsByManager[managerId].Where(visited.Add))
            {
                result.Add(reportId);
                toProcess.Enqueue(reportId);
            }
        }
        return result;
    }

    public async Task<List<LeaveApplication>> GetActionableLeaveApplicationsAsync(
        string userId,
        bool canApproveAny,
        CancellationToken cancellationToken = default)
    {
        var subordinateIds = canApproveAny
            ? new HashSet<string>()
            : await GetAllSubordinateUserIdsAsync(userId, cancellationToken);
        return await GetActionableLeaveApplications(userId, canApproveAny, subordinateIds)
            .Include(leave => leave.User)
            .OrderBy(leave => leave.SubmittedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<ApprovalCountSnapshot> GetSnapshotAsync(
        string userId,
        ApprovalAccess access,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var subordinateIds = access.CanApproveAnyLeave
            ? new HashSet<string>()
            : await GetAllSubordinateUserIdsAsync(userId, cancellationToken);

        var billing = await billingInboxService.GetActionableBillingCountAsync(
            userId, access.CanApproveBilling, cancellationToken);
        var expenses = await GetActionableExpenseTasks(userId, access.CanApproveExpenses)
            .CountAsync(cancellationToken);
        var purchaseOrderApprovalCount = await GetActionablePurchaseOrderTasks(userId, access.CanApprovePurchaseOrders, access.CanExecuteProcurement)
            .CountAsync(cancellationToken);
        var deliveryAcceptanceCount = await GetDeliveryAcceptanceEligiblePurchaseOrders(userId)
            .CountAsync(cancellationToken);
        var returnedDeliveryAcceptanceCount = await GetReturnedDeliveryAcceptanceOrdersForSubmitter(userId)
            .CountAsync(cancellationToken);
        var deliveryAcceptanceApprovalCount = await GetActionableDeliveryAcceptanceTasks(userId, access.CanApprovePurchaseOrders)
            .CountAsync(cancellationToken);
        var purchaseOrders = purchaseOrderApprovalCount + deliveryAcceptanceCount + returnedDeliveryAcceptanceCount + deliveryAcceptanceApprovalCount;
        var purchaseOrderReturns = await GetReturnedPurchaseOrdersForRequester(userId)
            .CountAsync(cancellationToken);
        var assetCandidates = access.CanManageAssets
            ? await dbContext.AssetCandidates.AsNoTracking()
                .CountAsync(candidate => candidate.Status == AssetCandidateStatus.Pending ||
                    (candidate.Status == AssetCandidateStatus.ConfirmedForRegistration &&
                     !dbContext.Assets.Any(asset => asset.AssetCandidateId == candidate.Id)), cancellationToken)
            : 0;
        var supplierInvoices = access.CanRegisterSupplierInvoices
            ? await GetSupplierInvoiceRegistrationOrders(userId).CountAsync(cancellationToken)
            : 0;
        var procurementInvoices = access.CanExecuteProcurement
            ? await GetProcurementInvoiceFollowUpOrders().CountAsync(cancellationToken)
            : 0;
        var supplierPrepaymentApprovals = await GetActionableAdvanceApprovals(userId, access.CanApprovePayments, access.CanExecutePayments)
            .CountAsync(cancellationToken);
        var supplierPrepaymentRequests = access.CanCreatePayments && access.CanViewPayables
            ? await GetActionableAdvanceMilestones(userId).CountAsync(cancellationToken)
            : 0;
        var explicitAp = Procurement.PurchaseContractAccess.WithExplicitDuty(dbContext, AppPermissionNames.CanCreatePayments, DateTimeOffset.UtcNow);
        var explicitPayables = Procurement.PurchaseContractAccess.WithExplicitDuty(dbContext, AppPermissionNames.CanViewPayables, DateTimeOffset.UtcNow);
        var explicitFinance = Procurement.PurchaseContractAccess.WithExplicitDuty(dbContext, AppPermissionNames.CanApprovePayments, DateTimeOffset.UtcNow);
        var supplierPrepaymentOffsetProposals = access.CanCreatePayments && access.CanViewPayables
            ? await dbContext.SupplierPrepayments.AsNoTracking().CountAsync(advance =>
                advance.Status == SupplierPrepaymentStatus.Paid && advance.Amount > advance.OffsetAmount &&
                (!advance.Milestone!.PurchaseContract!.UsesDutyWorkflow || (advance.RequestedById == userId && explicitAp.Any(u => u.Id == userId) && explicitPayables.Any(u => u.Id == userId))) &&
                dbContext.Payables.Any(payable =>
                    payable.DeliveryAcceptance != null && advance.Milestone != null &&
                    payable.DeliveryAcceptance.PurchaseOrderId == advance.Milestone.PurchaseOrderId &&
                    payable.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved &&
                    payable.SupplierId == advance.SupplierId && payable.BuyerCompanyEntityId == advance.CompanyEntityId &&
                    payable.Currency == advance.Currency && payable.Status != PayableStatus.Cancelled &&
                    payable.Status != PayableStatus.Settled &&
                    payable.OriginalAmount > payable.SettledAmount +
                        (dbContext.SupplierAdvanceOffsets.Where(offset => offset.PayableId == payable.Id &&
                            offset.Status == SupplierAdvanceOffsetStatus.Proposed).Sum(offset => (decimal?)offset.Amount) ?? 0m) +
                        (dbContext.PaymentSettlements.Where(settlement => settlement.PayableId == payable.Id &&
                            settlement.Status == PaymentSettlementStatus.Reserved).Sum(settlement => (decimal?)settlement.Amount) ?? 0m)) &&
                advance.Amount > advance.OffsetAmount +
                    (dbContext.SupplierAdvanceOffsets.Where(offset => offset.PrepaymentId == advance.Id &&
                        offset.Status == SupplierAdvanceOffsetStatus.Proposed).Sum(offset => (decimal?)offset.Amount) ?? 0m),
                cancellationToken)
            : 0;
        var supplierPrepaymentOffsetConfirmations = access.CanApprovePayments
            ? await dbContext.SupplierAdvanceOffsets.AsNoTracking().CountAsync(offset =>
                offset.Status == SupplierAdvanceOffsetStatus.Proposed && offset.ProposedById != userId &&
                offset.Prepayment != null && offset.Prepayment.Status == SupplierPrepaymentStatus.Paid &&
                offset.Prepayment.RequestedById != userId &&
                (!offset.Prepayment.Milestone!.PurchaseContract!.UsesDutyWorkflow || explicitFinance.Any(u => u.Id == userId)) &&
                offset.Payable != null && offset.Payable.Status != PayableStatus.Cancelled &&
                offset.Payable.Status != PayableStatus.Settled &&
                offset.Payable.DeliveryAcceptance != null && offset.Payable.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved,
                cancellationToken)
            : 0;
        var supplierPrepayments = supplierPrepaymentApprovals + supplierPrepaymentRequests +
            supplierPrepaymentOffsetProposals + supplierPrepaymentOffsetConfirmations;
        var paymentApprovalCount = await GetActionablePaymentTasks(userId, access.CanApprovePayments)
            .CountAsync(cancellationToken);
        var paymentExecutionCount = access.CanExecutePayments
            ? await GetExecutablePayments(userId).CountAsync(cancellationToken)
            : 0;
        var payableRequestCount = 0;
        if (access.CanCreatePayments && access.CanViewPayables)
        {
            var entryService = new Aiursoft.EmployeeCenter.Services.Payments.PayablePaymentEntryService(dbContext);
            payableRequestCount = (await entryService.GetAsync(cancellationToken: cancellationToken)).Count(e => e.Eligible);
        }
        var payments = paymentApprovalCount + paymentExecutionCount + payableRequestCount;
        var requirements = await GetActionableRequirements(userId, access.CanApproveRequirements)
            .CountAsync(cancellationToken);
        var leave = await GetActionableLeaveApplications(userId, access.CanApproveAnyLeave, subordinateIds)
            .CountAsync(cancellationToken);
        var legacyReimbursements = await GetActionableLegacyReimbursements(
                userId, access.CanApproveLegacyReimbursements, access.LegacyReimbursementWritesEnabled)
            .CountAsync(cancellationToken);
        var invoiceConfirmations = await billingInboxService.GetPendingIssuedInvoiceAcknowledgementCountAsync(userId, cancellationToken);

        return new ApprovalCountSnapshot(
            billing,
            expenses,
            purchaseOrders,
            payments,
            requirements,
            leave,
            legacyReimbursements,
            invoiceConfirmations,
            purchaseOrderReturns,
            assetCandidates,
            supplierInvoices,
            supplierPrepayments,
            procurementInvoices,
            await GetActionablePurchaseContracts(userId).CountAsync(cancellationToken));
    }
}
