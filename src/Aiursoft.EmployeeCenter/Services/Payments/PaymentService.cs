using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Payments;

public class PaymentService(
    EmployeeCenterDbContext dbContext,
    DocumentSequenceService documentSequenceService,
    ProjectFinanceService projectFinanceService,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService,
    SupplierInvoiceService? supplierInvoiceService = null,
    PayablePaymentVoucherService? payableVouchers = null) : IScopedDependency
{
    public async Task<Payment?> CreateForApprovedExpenseClaimAsync(
        ExpenseClaim claim,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (claim.BusinessStatus != ExpenseClaimBusinessStatus.PaymentPending || claim.ApprovalStatus != ExpenseApprovalStatus.Approved)
            throw new InvalidOperationException("Only approved expense claims can create payments.");
        if (!claim.CompanyEntityId.HasValue || !await dbContext.CompanyEntities.AnyAsync(item =>
                item.Id == claim.CompanyEntityId && item.IsActive && item.CanOwnProjects, cancellationToken))
            throw new InvalidOperationException("The expense claim company must be active and have the owning company role.");
        var existing = await dbContext.Payments.SingleOrDefaultAsync(item => item.ExpenseClaimId == claim.Id, cancellationToken);
        if (existing != null) return existing;

        await ExpenseInvoiceCompliance.RequireAsync(dbContext, claim.Id, cancellationToken);
        var decimalPlaces = await currencyService.GetDecimalPlacesAsync(claim.ClaimCurrency, cancellationToken);
        var approvedItems = ExpenseClaimAmountCalculator.GetEffectiveApprovedItemAmounts(claim, decimalPlaces);
        var employeeItems = approvedItems.Where(value =>
                ExpensePaymentSourceCodes.IsEmployeeReimbursable(value.Item.PaymentMethod) && value.Amount > 0)
            .ToList();
        var amount = employeeItems.Sum(value => value.Amount);
        if (amount == 0)
        {
            auditService.Append("ExpenseClaim", claim.Id.ToString(), "EmployeePaymentSkipped", actor, metadata: new
            {
                EmployeePaymentAmount = amount,
                CompanyPaidAmount = approvedItems.Where(value => ExpensePaymentSourceCodes.IsCompanyPaid(value.Item.PaymentMethod)).Sum(value => value.Amount)
            });
            return null;
        }
        await currencyService.ValidateAmountScaleAsync(claim.ClaimCurrency, amount, "Payment amount", cancellationToken: cancellationToken);
        if (employeeItems.Any(value => value.Item.PaidById == null && !string.IsNullOrWhiteSpace(value.Item.PaidByDisplayName)))
            throw new InvalidOperationException("A recorded reimbursement payer no longer exists. Return the claim and explicitly reassign its expense items.");
        var payeeIds = employeeItems.Select(value => value.Item.PaidById ?? claim.SubmitterId).Distinct().ToList();
        if (payeeIds.Count != 1)
            throw new InvalidOperationException("All employee-reimbursable items in one expense claim must use the same payee.");
        var payeeId = payeeIds[0];
        var payeeDisplayName = payeeId == claim.SubmitterId
            ? claim.SubmitterDisplayName
            : employeeItems.First(value => value.Item.PaidById == payeeId).Item.PaidByDisplayName;
        var payee = await dbContext.Users.SingleOrDefaultAsync(user => user.Id == payeeId, cancellationToken)
            ?? throw new InvalidOperationException("The reimbursement payee no longer exists. Return the claim and explicitly reassign its expense items.");
        if (string.IsNullOrWhiteSpace(payee.BankName) ||
            string.IsNullOrWhiteSpace(payee.BankAccountName) ||
            string.IsNullOrWhiteSpace(payee.BankAccount))
            throw new InvalidOperationException("The reimbursement payee must complete bank name, account name, and bank account details before finance approval.");

        var payment = new Payment
        {
            PaymentNo = await documentSequenceService.NextPaymentNoAsync(cancellationToken),
            CompanyEntityId = claim.CompanyEntityId ?? throw new InvalidOperationException("The claim has no company entity."),
            ExpenseClaimId = claim.Id,
            Purpose = PaymentPurpose.ExpenseClaim,
            PayeeUserId = payeeId,
            PayeeDisplayName = payeeDisplayName,
            RecipientBankNameSnapshot = payee.BankName.Trim(),
            RecipientAccountNameSnapshot = payee.BankAccountName.Trim(),
            RecipientBankAccountSnapshot = payee.BankAccount.Trim(),
            RecipientAccountLast4 = LastFour(payee.BankAccount),
            EvidenceStatus = PaymentEvidenceStatus.Pending,
            Amount = amount,
            Currency = claim.ClaimCurrency,
            Description = $"Expense claim {claim.ClaimNo}: {claim.Title}",
            BusinessStatus = PaymentBusinessStatus.Approved,
            ApprovalStatus = PaymentApprovalStatus.Approved,
            ExecutionStatus = PaymentExecutionStatus.Pending,
            RequestedById = claim.SubmitterId,
            SubmittedAt = DateTime.UtcNow
        };
        var allocationWeights = employeeItems.Select(value => new
            {
                CostObjectId = value.Item.ResolveOwningCostObjectId()
                    ?? throw new InvalidOperationException($"Expense item {value.Item.Sequence} has no single owning project."),
                Weight = value.Amount
            })
            .GroupBy(value => value.CostObjectId)
            .OrderBy(group => group.Key)
            .Select(group => new { CostObjectId = group.Key, Weight = group.Sum(value => value.Weight) })
            .ToList();
        foreach (var allocation in ExpenseClaimAmountCalculator.AllocateAmount(allocationWeights, value => value.Weight, amount, decimalPlaces))
        {
            payment.Allocations.Add(new PaymentAllocation
            {
                CostObjectId = allocation.Value.CostObjectId,
                Amount = allocation.Amount
            });
        }
        dbContext.Payments.Add(payment);
        auditService.Append("Payment", payment.Id.ToString(), "CreatedFromExpenseClaim", actor, after: new
        {
            payment.PaymentNo,
            claim.Id,
            payment.Amount,
            PaymentSource = ExpensePaymentSourceCodes.EmployeePersonalAdvance
        });
        outboxService.Enqueue("PaymentCreated", new { payment.Id, payment.PaymentNo, ExpenseClaimId = claim.Id, payment.Amount });
        return payment;
    }

    public async Task<Payment> CreateDirectPaymentDraftAsync(
        int companyEntityId,
        string? payeeUserId,
        string? payeeDisplayName,
        decimal amount,
        string currency,
        string description,
        IReadOnlyDictionary<int, decimal> allocations,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0 || allocations.Count == 0 || allocations.Values.Sum() != amount)
            throw new InvalidOperationException("Payment allocations must equal the payment amount.");
        if (!await dbContext.CompanyEntities.AnyAsync(item => item.Id == companyEntityId &&
                item.IsActive && item.CanOwnProjects, cancellationToken))
            throw new InvalidOperationException("Select an active company with the owning company role.");
        if (string.IsNullOrWhiteSpace(payeeUserId) && string.IsNullOrWhiteSpace(payeeDisplayName))
            throw new InvalidOperationException("Enter an external payee name or select a payee user.");
        if (!string.IsNullOrWhiteSpace(payeeUserId))
        {
            payeeDisplayName = await dbContext.Users.Where(user => user.Id == payeeUserId)
                .Select(user => user.DisplayName)
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("Select an existing payee user.");
        }
        var normalizedCurrency = await currencyService.NormalizeAndValidateAmountAsync(
            currency, amount, "Payment amount", cancellationToken: cancellationToken);
        var payment = new Payment
        {
            PaymentNo = await documentSequenceService.NextPaymentNoAsync(cancellationToken),
            CompanyEntityId = companyEntityId,
            PayeeUserId = payeeUserId,
            PayeeDisplayName = payeeDisplayName?.Trim(),
            Amount = amount,
            Currency = normalizedCurrency,
            Description = description.Trim(),
            Purpose = PaymentPurpose.DirectProject,
            RequestedById = actor.Id
        };
        foreach (var allocation in allocations)
        {
            var costObject = await dbContext.CostObjects.Include(item => item.Project).SingleOrDefaultAsync(item => item.Id == allocation.Key && item.IsActive, cancellationToken)
                ?? throw new InvalidOperationException("Select active project cost objects.");
            var project = costObject.Project ?? throw new InvalidOperationException("Select project cost objects.");
            var canUseProject = project.CreatedById == actor.Id || project.ManagerId == actor.Id ||
                                await dbContext.ProjectMembers.AnyAsync(member =>
                                    member.ProjectId == project.Id && member.UserId == actor.Id && member.IsActive,
                                    cancellationToken);
            if (!canUseProject)
                throw new InvalidOperationException("Select project cost objects that you participate in.");
            if (costObject.CompanyEntityId != companyEntityId || costObject.Currency != payment.Currency)
                throw new InvalidOperationException("All allocations must match the payment company entity and currency.");
            payment.Allocations.Add(new PaymentAllocation { CostObjectId = allocation.Key, Amount = allocation.Value });
        }
        dbContext.Payments.Add(payment);
        auditService.Append("Payment", payment.Id.ToString(), "DraftCreated", actor, after: new { payment.PaymentNo, payment.Amount, payment.Currency });
        outboxService.Enqueue("PaymentDraftCreated", new { payment.Id, payment.PaymentNo });
        await dbContext.SaveChangesAsync(cancellationToken);
        return payment;
    }

    public async Task<Payment> CreatePayablePaymentDraftAsync(
        IReadOnlyDictionary<Guid, decimal> settlements,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (settlements.Count == 0 || settlements.Values.Any(amount => amount <= 0))
            throw new InvalidOperationException("Select positive payable settlement amounts.");
        var payableIds = settlements.Keys.ToArray();
        var payables = await dbContext.Payables
            .Include(item => item.Supplier)
            .Include(item => item.DeliveryAcceptance)!.ThenInclude(item => item!.PurchaseOrder)
            .Where(item => payableIds.Contains(item.Id))
            .ToListAsync(cancellationToken);
        if (payables.Count != payableIds.Length) throw new InvalidOperationException("One or more payables do not exist.");
        var first = payables[0];
        foreach (var settlement in settlements)
            await currencyService.ValidateAmountScaleAsync(first.Currency, settlement.Value, "Settlement amount", cancellationToken: cancellationToken);
        if (!await dbContext.CompanyEntities.AnyAsync(item => item.Id == first.BuyerCompanyEntityId &&
                item.IsActive && item.CanOwnProjects, cancellationToken))
            throw new InvalidOperationException("Select payables belonging to an active company with the owning company role.");
        if (payables.Any(item => item.Status is PayableStatus.Settled or PayableStatus.Cancelled ||
                                 item.SupplierId != first.SupplierId ||
                                 item.BuyerCompanyEntityId != first.BuyerCompanyEntityId ||
                                 item.Currency != first.Currency))
            throw new InvalidOperationException("Payables must be open and use one supplier, buyer company, and currency.");
        if (!PayablePaymentEntryService.HasBankDetails(first.Supplier) || first.Supplier is not { IsActive: true })
            throw new InvalidOperationException("供应商收款银行资料不完整或供应商已停用；请由授权人员核实并补齐后申请。");
        var payment = new Payment
        {
            PaymentNo = await documentSequenceService.NextPaymentNoAsync(cancellationToken),
            CompanyEntityId = first.BuyerCompanyEntityId,
            SupplierId = first.SupplierId,
            PayeeDisplayName = first.Supplier?.LegalName,
            RecipientBankNameSnapshot = first.Supplier!.BankName!.Trim(),
            RecipientAccountNameSnapshot = first.Supplier.BankAccountName!.Trim(),
            RecipientBankAccountSnapshot = first.Supplier.BankAccount!.Trim(),
            RecipientAccountLast4 = LastFour(first.Supplier.BankAccount),
            Amount = settlements.Values.Sum(),
            Currency = first.Currency,
            Description = $"Supplier payable settlement: {first.Supplier?.LegalName}",
            Purpose = PaymentPurpose.PayableSettlement,
            RequestedById = actor.Id
        };
        var paymentAllocationAmounts = new Dictionary<int, decimal>();
        foreach (var item in settlements)
        {
            var payable = payables.Single(value => value.Id == item.Key);
            var proposedOffsets = await dbContext.SupplierAdvanceOffsets.Where(value => value.PayableId == payable.Id &&
                    value.Status == SupplierAdvanceOffsetStatus.Proposed).SumAsync(value => value.Amount, cancellationToken);
            if (item.Value > payable.OriginalAmount - payable.SettledAmount - proposedOffsets)
                throw new InvalidOperationException("Settlement amount exceeds the available payable balance.");
            payment.Settlements.Add(new PaymentSettlement { PayableId = item.Key, Amount = item.Value });
            var acceptance = payable.DeliveryAcceptance ?? throw new InvalidOperationException("Payable acceptance no longer exists.");
            var actualCosts = await dbContext.ProjectCosts.Where(cost =>
                    cost.SourceType == ProjectCostSourceType.DeliveryAcceptance &&
                    cost.SourceId == acceptance.Id.ToString() &&
                    cost.Status == ProjectCostStatus.Actual)
                .OrderBy(cost => cost.CostObjectId).ToListAsync(cancellationToken);
            if (actualCosts.Count == 0 || actualCosts.Sum(cost => cost.Amount) != payable.OriginalAmount)
                throw new InvalidOperationException("Payable project cost attribution is incomplete.");
            var raw = actualCosts.Select(cost => new
            {
                cost.CostObjectId,
                Amount = decimal.Round(item.Value * cost.Amount / payable.OriginalAmount, 4, MidpointRounding.AwayFromZero)
            }).ToList();
            var difference = item.Value - raw.Sum(value => value.Amount);
            for (var index = 0; index < raw.Count; index++)
            {
                var amount = raw[index].Amount + (index == raw.Count - 1 ? difference : 0);
                paymentAllocationAmounts[raw[index].CostObjectId] = paymentAllocationAmounts.GetValueOrDefault(raw[index].CostObjectId) + amount;
            }
        }
        foreach (var allocation in paymentAllocationAmounts)
            payment.Allocations.Add(new PaymentAllocation { CostObjectId = allocation.Key, Amount = allocation.Value });
        dbContext.Payments.Add(payment);
        auditService.Append("Payment", payment.Id.ToString(), "PayableSettlementDraftCreated", actor, after: new { payment.PaymentNo, payment.SupplierId, payment.Amount, Count = settlements.Count });
        outboxService.Enqueue("PayablePaymentDraftCreated", new { payment.Id, payment.PaymentNo, payment.Amount });
        await dbContext.SaveChangesAsync(cancellationToken);
        return payment;
    }

    public async Task SubmitPayablePaymentAsync(Guid paymentId, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var payment = await dbContext.Payments.Include(item => item.Supplier)
            .Include(item => item.Settlements).ThenInclude(item => item.Payable)
            .Include(item => item.Allocations).ThenInclude(item => item.CostObject)!.ThenInclude(item => item!.Project)
            .Include(item => item.ApprovalTasks)
            .SingleOrDefaultAsync(item => item.Id == paymentId && item.RequestedById == actor.Id && item.Purpose == PaymentPurpose.PayableSettlement, cancellationToken)
            ?? throw new KeyNotFoundException("Payable payment not found.");
        if (payment.Version != expectedVersion) throw new DbUpdateConcurrencyException("The payment changed concurrently.");
        if (payment.BusinessStatus is not (PaymentBusinessStatus.Draft or PaymentBusinessStatus.Returned))
            throw new InvalidOperationException("Only draft or returned payable payments can be submitted.");
        if (payment.Settlements.Count == 0 || payment.Settlements.Sum(item => item.Amount) != payment.Amount)
            throw new InvalidOperationException("Payable settlements must equal the payment amount.");
        await TouchPaymentSettlementVersionAsync(payment, cancellationToken);
        foreach (var settlement in payment.Settlements.OrderBy(item => item.PayableId))
        {
            var payable = settlement.Payable ?? throw new InvalidOperationException("Payable no longer exists.");
            if (payable.Status is PayableStatus.Settled or PayableStatus.Cancelled || payable.SupplierId != payment.SupplierId ||
                payable.BuyerCompanyEntityId != payment.CompanyEntityId || payable.Currency != payment.Currency)
                throw new InvalidOperationException("Payable no longer matches the payment.");
            await TouchPayableVersionAsync(payable, cancellationToken);
            var reserved = await dbContext.PaymentSettlements.Where(item =>
                    item.PayableId == payable.Id && item.PaymentId != payment.Id &&
                    (item.Status == PaymentSettlementStatus.Reserved || item.Status == PaymentSettlementStatus.Settled))
                .SumAsync(item => item.Amount, cancellationToken);
            var proposedOffsets = await dbContext.SupplierAdvanceOffsets.Where(item =>
                    item.PayableId == payable.Id && item.Status == SupplierAdvanceOffsetStatus.Proposed)
                .SumAsync(item => item.Amount, cancellationToken);
            if (reserved + proposedOffsets + settlement.Amount > payable.OriginalAmount)
                throw new InvalidOperationException("Settlement exceeds the payable balance.");
            settlement.Status = PaymentSettlementStatus.Reserved;
        }
        if (payment.Allocations.Count == 0 || payment.Allocations.Sum(item => item.Amount) != payment.Amount)
            throw new InvalidOperationException("Payable payment project allocations are incomplete.");
        var managers = payment.Allocations.Select(item => item.CostObject?.Project ?? throw new InvalidOperationException("Payment project no longer exists."))
            .DistinctBy(item => item.Id).OrderBy(item => item.Id).ToList();
        var attempt = (payment.ApprovalTasks.Count == 0 ? 0 : payment.ApprovalTasks.Max(item => item.Attempt)) + 1;
        foreach (var old in payment.ApprovalTasks.Where(item => item.Status is PaymentApprovalTaskStatus.Pending or PaymentApprovalTaskStatus.Waiting)) old.Status = PaymentApprovalTaskStatus.Cancelled;
        foreach (var project in managers)
        {
            var assignee = project.ManagerId;
            if (string.IsNullOrWhiteSpace(assignee) || assignee == actor.Id) assignee = actor.ManagerId;
            if (string.IsNullOrWhiteSpace(assignee) || assignee == actor.Id)
                throw new InvalidOperationException($"Project {project.Code} requires an independent payment approver.");
            payment.ApprovalTasks.Add(new PaymentApprovalTask
            {
                Attempt = attempt,
                StepType = PaymentApprovalStepType.ProjectManager,
                Sequence = 1,
                ProjectId = project.Id,
                AssigneeUserId = assignee,
                AssigneeDisplayName = await dbContext.Users.Where(user => user.Id == assignee).Select(user => user.DisplayName).SingleAsync(cancellationToken),
                Status = PaymentApprovalTaskStatus.Pending
            });
        }
        payment.ApprovalTasks.Add(new PaymentApprovalTask { Attempt = attempt, StepType = PaymentApprovalStepType.Finance, Sequence = 2, RequiredPermission = AppPermissionNames.CanApprovePayments, Status = PaymentApprovalTaskStatus.Waiting });
        payment.BusinessStatus = PaymentBusinessStatus.Approval;
        payment.ApprovalStatus = PaymentApprovalStatus.Pending;
        payment.SubmittedAt = DateTime.UtcNow;
        payment.UpdateTime = DateTime.UtcNow;
        auditService.Append("Payment", payment.Id.ToString(), "PayableSettlementSubmitted", actor);
        outboxService.Enqueue("PayablePaymentSubmitted", new { payment.Id, payment.PaymentNo, payment.Amount });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SubmitDirectPaymentAsync(Guid paymentId, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var payment = await dbContext.Payments.Include(item => item.Allocations).ThenInclude(item => item.CostObject)!.ThenInclude(item => item!.Project).Include(item => item.ApprovalTasks)
            .SingleOrDefaultAsync(item => item.Id == paymentId && item.RequestedById == actor.Id && item.Purpose == PaymentPurpose.DirectProject, cancellationToken)
            ?? throw new KeyNotFoundException("Payment not found.");
        if (payment.Version != expectedVersion) throw new DbUpdateConcurrencyException("The payment changed concurrently.");
        if (payment.BusinessStatus is not (PaymentBusinessStatus.Draft or PaymentBusinessStatus.Returned))
            throw new InvalidOperationException("Only draft or returned payments can be submitted.");
        if (payment.Allocations.Sum(item => item.Amount) != payment.Amount)
            throw new InvalidOperationException("Payment allocations must equal the payment amount.");
        var projects = payment.Allocations.Select(item => item.CostObject!.Project!).DistinctBy(item => item.Id).OrderBy(item => item.Id).ToList();
        foreach (var project in projects)
        {
            if (project.Status != ProjectStatus.Active) throw new InvalidOperationException($"Project {project.Code} is not active.");
            var canUseProject = project.CreatedById == actor.Id || project.ManagerId == actor.Id ||
                                await dbContext.ProjectMembers.AnyAsync(member =>
                                    member.ProjectId == project.Id && member.UserId == actor.Id && member.IsActive,
                                    cancellationToken);
            if (!canUseProject) throw new InvalidOperationException($"You no longer have access to project {project.Code}.");
            var budget = await dbContext.ProjectBudgets.SingleOrDefaultAsync(item => item.ProjectId == project.Id && item.Status == ProjectBudgetStatus.Active, cancellationToken);
            if (budget != null)
            {
                var projectAmount = payment.Allocations.Where(item => item.CostObject!.ProjectId == project.Id).Sum(item => item.Amount);
                var summary = await projectFinanceService.GetBudgetSummaryAsync(project.Id, cancellationToken);
                if (projectAmount > summary.Available) throw new InvalidOperationException($"Project {project.Code} budget is insufficient.");
            }
        }
        var attempt = (payment.ApprovalTasks.Count == 0 ? 0 : payment.ApprovalTasks.Max(item => item.Attempt)) + 1;
        foreach (var old in payment.ApprovalTasks.Where(item => item.Status is PaymentApprovalTaskStatus.Pending or PaymentApprovalTaskStatus.Waiting)) old.Status = PaymentApprovalTaskStatus.Cancelled;
        foreach (var project in projects)
        {
            var assignee = project.ManagerId;
            if (string.IsNullOrWhiteSpace(assignee) || assignee == actor.Id || assignee == payment.PayeeUserId)
                assignee = actor.ManagerId;
            if (string.IsNullOrWhiteSpace(assignee) || assignee == actor.Id || assignee == payment.PayeeUserId)
                throw new InvalidOperationException($"Project {project.Code} requires an independent approver who is not the payee.");
            payment.ApprovalTasks.Add(new PaymentApprovalTask { Attempt = attempt, StepType = PaymentApprovalStepType.ProjectManager, Sequence = 1, ProjectId = project.Id, AssigneeUserId = assignee, AssigneeDisplayName = await dbContext.Users.Where(user => user.Id == assignee).Select(user => user.DisplayName).SingleAsync(cancellationToken), Status = PaymentApprovalTaskStatus.Pending });
        }
        payment.ApprovalTasks.Add(new PaymentApprovalTask { Attempt = attempt, StepType = PaymentApprovalStepType.Finance, Sequence = 2, RequiredPermission = AppPermissionNames.CanApprovePayments, Status = PaymentApprovalTaskStatus.Waiting });
        await projectFinanceService.CommitDirectPaymentAsync(payment, actor, cancellationToken);
        payment.BusinessStatus = PaymentBusinessStatus.Approval;
        payment.ApprovalStatus = PaymentApprovalStatus.Pending;
        payment.SubmittedAt = DateTime.UtcNow;
        payment.UpdateTime = DateTime.UtcNow;
        auditService.Append("Payment", payment.Id.ToString(), "Submitted", actor);
        outboxService.Enqueue("PaymentSubmitted", new { payment.Id, payment.PaymentNo });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ActAsync(long taskId, PaymentApprovalTaskStatus action, string comment, User actor, bool canApproveFinance, CancellationToken cancellationToken = default)
    {
        if (action is not (PaymentApprovalTaskStatus.Approved or PaymentApprovalTaskStatus.Returned or PaymentApprovalTaskStatus.Rejected)) throw new InvalidOperationException("Invalid action.");
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var task = await dbContext.PaymentApprovalTasks
            .Include(item => item.Payment)!.ThenInclude(item => item!.ApprovalTasks)
            .Include(item => item.Payment)!.ThenInclude(item => item!.Settlements)
            .SingleOrDefaultAsync(item => item.Id == taskId, cancellationToken)
            ?? throw new KeyNotFoundException("Payment approval task not found.");
        var payment = task.Payment!;
        if (task.Status != PaymentApprovalTaskStatus.Pending) throw new InvalidOperationException("Only pending tasks can be processed.");
        if (task.StepType == PaymentApprovalStepType.ProjectManager && task.AssigneeUserId != actor.Id) throw new UnauthorizedAccessException("Task assigned to another user.");
        if (task.StepType == PaymentApprovalStepType.Finance && !canApproveFinance) throw new UnauthorizedAccessException("Finance approval required.");
        if (payment.RequestedById == actor.Id || payment.PayeeUserId == actor.Id)
            throw new InvalidOperationException("You cannot approve a payment that you requested or that is payable to you.");
        task.Status = action; task.ActedById = actor.Id; task.ActedByDisplayName = actor.DisplayName; task.Comment = comment.Trim(); task.ActedAt = DateTime.UtcNow;
        if (action is PaymentApprovalTaskStatus.Returned or PaymentApprovalTaskStatus.Rejected)
        {
            foreach (var other in payment.ApprovalTasks.Where(item => item.Id != task.Id && item.Status is PaymentApprovalTaskStatus.Pending or PaymentApprovalTaskStatus.Waiting)) other.Status = PaymentApprovalTaskStatus.Cancelled;
            payment.BusinessStatus = action == PaymentApprovalTaskStatus.Returned ? PaymentBusinessStatus.Returned : PaymentBusinessStatus.Rejected;
            payment.ApprovalStatus = action == PaymentApprovalTaskStatus.Returned ? PaymentApprovalStatus.Returned : PaymentApprovalStatus.Rejected;
            if (payment.Purpose == PaymentPurpose.PayableSettlement)
            {
                foreach (var settlement in payment.Settlements.Where(item => item.Status == PaymentSettlementStatus.Reserved))
                    settlement.Status = PaymentSettlementStatus.Proposed;
            }
            else if (payment.Purpose == PaymentPurpose.DirectProject)
            {
                await projectFinanceService.ReleaseDirectPaymentAsync(payment.Id, actor, cancellationToken);
            }
        }
        else if (task.StepType == PaymentApprovalStepType.ProjectManager && payment.ApprovalTasks.Where(item => item.Attempt == task.Attempt && item.StepType == PaymentApprovalStepType.ProjectManager).All(item => item.Id == task.Id || item.Status == PaymentApprovalTaskStatus.Approved))
        {
            payment.ApprovalTasks.Single(item => item.Attempt == task.Attempt && item.StepType == PaymentApprovalStepType.Finance).Status = PaymentApprovalTaskStatus.Pending;
        }
        else if (task.StepType == PaymentApprovalStepType.Finance)
        {
            payment.BusinessStatus = PaymentBusinessStatus.Approved;
            payment.ApprovalStatus = PaymentApprovalStatus.Approved;
            payment.ExecutionStatus = PaymentExecutionStatus.Pending;
        }
        payment.UpdateTime = DateTime.UtcNow;
        auditService.Append("Payment", payment.Id.ToString(), $"Task{action}", actor, metadata: new { task.Id, Step = task.StepType.ToString() });
        outboxService.Enqueue("PaymentTaskActed", new { payment.Id, TaskId = task.Id, Action = action.ToString() });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task TouchPaymentSettlementVersionAsync(Payment payment, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            payment.SettlementVersion++;
            return;
        }
        var expected = payment.SettlementVersion;
        var updated = await dbContext.Payments.Where(item => item.Id == payment.Id && item.SettlementVersion == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.SettlementVersion, item => item.SettlementVersion + 1), cancellationToken);
        if (updated != 1) throw new DbUpdateConcurrencyException("The payment settlement balance changed concurrently.");
        SynchronizeVersion(dbContext.Entry(payment).Property(item => item.SettlementVersion), expected + 1);
    }

    private async Task TouchPayableVersionAsync(Payable payable, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            payable.Version++;
            return;
        }
        var expected = payable.Version;
        var updated = await dbContext.Payables.Where(item => item.Id == payable.Id && item.Version == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1), cancellationToken);
        if (updated != 1) throw new DbUpdateConcurrencyException("The payable settlement balance changed concurrently.");
        SynchronizeVersion(dbContext.Entry(payable).Property(item => item.Version), expected + 1);
    }

    private static void SynchronizeVersion(Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry property, long value)
    {
        property.CurrentValue = value;
        property.OriginalValue = value;
        property.IsModified = false;
    }

    public Task ExecuteAsync(Guid paymentId, int sourceAccountId, int destinationAccountId, User actor, CancellationToken cancellationToken = default) =>
        ExecuteAsync(paymentId, sourceAccountId, destinationAccountId, null, null, actor, cancellationToken);

    public async Task ExecuteAsync(
        Guid paymentId,
        int sourceAccountId,
        int destinationAccountId,
        string? bankTransferReference,
        string? paymentVoucherPath,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transactionScope = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken) : null;
        var payment = await dbContext.Payments
            .Include(item => item.ExpenseClaim)
            .Include(item => item.Allocations)
            .Include(item => item.Settlements).ThenInclude(item => item.Payable).ThenInclude(item => item!.DeliveryAcceptance)
            .SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken)
            ?? throw new KeyNotFoundException("Payment not found.");
        if (payment.BusinessStatus != PaymentBusinessStatus.Approved || payment.ExecutionStatus != PaymentExecutionStatus.Pending) throw new InvalidOperationException("Only approved pending payments can be executed.");
        if (payment.LedgerTransactionId.HasValue) throw new InvalidOperationException("The payment already has a Ledger transaction.");
        if (payment.RequestedById == actor.Id || payment.PayeeUserId == actor.Id)
            throw new InvalidOperationException("You cannot execute a payment that you requested or that is payable to you.");
        if (await dbContext.PaymentApprovalTasks.AnyAsync(task => task.PaymentId == payment.Id &&
                task.ActedById == actor.Id && task.Status == PaymentApprovalTaskStatus.Approved, cancellationToken))
            throw new InvalidOperationException("The person recording payment must not be one of its approvers.");
        if (payment.ExpenseClaimId.HasValue || payment.Purpose == PaymentPurpose.ExpenseClaim)
            await ExpenseInvoiceCompliance.RequireAsync(dbContext, payment.ExpenseClaimId ?? Guid.Empty, cancellationToken);
        if (payment.Purpose == PaymentPurpose.PayableSettlement)
        {
            if (string.IsNullOrWhiteSpace(payment.RecipientBankNameSnapshot) ||
                string.IsNullOrWhiteSpace(payment.RecipientAccountNameSnapshot) ||
                string.IsNullOrWhiteSpace(payment.RecipientBankAccountSnapshot))
                throw new InvalidOperationException("供应商付款缺少不可变收款账户快照，请联系财务核实，禁止执行。");
            if (supplierInvoiceService == null)
                throw new InvalidOperationException("Supplier invoice validation is unavailable; payable payments cannot be executed.");
            if (payment.Settlements.Count == 0 || payment.Settlements.Sum(s => s.Amount) != payment.Amount)
                throw new InvalidOperationException("Payable settlements must equal the payment amount.");
            if (payment.Settlements.Any(s => s.Amount <= 0))
                throw new InvalidOperationException("Select positive payable settlement amounts.");
            if (payment.Settlements.Any(s => s.Status != PaymentSettlementStatus.Reserved))
                throw new InvalidOperationException("Payable settlement is not reserved.");
            var cashByOrder = payment.Settlements.GroupBy(s => s.Payable?.DeliveryAcceptance?.PurchaseOrderId
                ?? throw new InvalidOperationException("Payable has no purchase order."))
                .ToDictionary(group => group.Key, group => group.Sum(s => s.Amount));
            await PurchaseOrderCashGuard.RequireCapacityAsync(dbContext, cashByOrder,
                payment.CompanyEntityId, payment.SupplierId, payment.Currency, cancellationToken);
            await supplierInvoiceService.RequireForPayablePaymentAsync(payment, cancellationToken);
            var voucher = await (payableVouchers ?? throw new InvalidOperationException("Payment voucher validation is unavailable."))
                .RegisterAsync(payment.Id, paymentVoucherPath, actor, cancellationToken);
            paymentVoucherPath = voucher.StoragePath;
            bankTransferReference = string.IsNullOrWhiteSpace(bankTransferReference) ? null : bankTransferReference.Trim();
        }
        if (payment.Purpose == PaymentPurpose.ExpenseClaim)
        {
            if (string.IsNullOrWhiteSpace(payment.RecipientBankNameSnapshot) ||
                string.IsNullOrWhiteSpace(payment.RecipientAccountNameSnapshot) ||
                string.IsNullOrWhiteSpace(payment.RecipientBankAccountSnapshot) ||
                string.IsNullOrWhiteSpace(payment.RecipientAccountLast4))
                throw new InvalidOperationException("This employee reimbursement has no immutable recipient account snapshot. Record it as a payment-information exception; do not execute or reconstruct it.");
            if (string.IsNullOrWhiteSpace(bankTransferReference))
                throw new InvalidOperationException("Bank transfer reference is required before executing an employee reimbursement.");
            if (string.IsNullOrWhiteSpace(paymentVoucherPath))
                throw new InvalidOperationException("Upload the payment voucher before executing an employee reimbursement.");
            bankTransferReference = bankTransferReference.Trim();
            if (bankTransferReference.Length > 100)
                throw new InvalidOperationException("Bank transfer reference cannot exceed 100 characters.");
            paymentVoucherPath = paymentVoucherPath.Trim();
            if (paymentVoucherPath.Length > 500)
                throw new InvalidOperationException("Payment voucher path cannot exceed 500 characters.");
        }
        var source = await dbContext.FinanceAccounts.FindAsync([sourceAccountId], cancellationToken);
        var destination = await dbContext.FinanceAccounts.FindAsync([destinationAccountId], cancellationToken);
        var validDestination = payment.Purpose == PaymentPurpose.PayableSettlement
            ? destination?.AccountType == FinanceAccountType.Liability
            : destination?.AccountType is FinanceAccountType.Expense or FinanceAccountType.Liability;
        if (source == null || destination == null || source.CompanyEntityId != payment.CompanyEntityId || destination.CompanyEntityId != payment.CompanyEntityId || source.Currency != payment.Currency || destination.Currency != payment.Currency || source.AccountType != FinanceAccountType.Asset ||
            (payment.Purpose == PaymentPurpose.PayableSettlement && source.IsSupplierAdvanceAccount) || !validDestination)
            throw new InvalidOperationException("Use matching active bank asset and expense/payable accounts from the payment company entity.");
        if (source.IsArchived || destination.IsArchived || source.Id == destination.Id) throw new InvalidOperationException("Select distinct active Ledger accounts.");
        var transaction = new Transaction
        {
            Description = $"Payment {payment.PaymentNo}: {payment.Description}",
            SourceAccountId = source.Id,
            DestinationAccountId = destination.Id,
            Amount = payment.Amount,
            ExchangeRate = 1,
            PaymentVoucherPath = paymentVoucherPath,
            TransactionTime = DateTime.UtcNow
        };
        dbContext.Transactions.Add(transaction);
        await dbContext.SaveChangesAsync(cancellationToken);
        payment.LedgerTransactionId = transaction.Id;
        payment.BankTransferReference = bankTransferReference;
        payment.PaymentVoucherPath = paymentVoucherPath;
        var suppliedEvidence = payment.Purpose is PaymentPurpose.ExpenseClaim or PaymentPurpose.PayableSettlement;
        payment.EvidenceStatus = suppliedEvidence
            ? PaymentEvidenceStatus.Complete
            : payment.EvidenceStatus;
        payment.EvidenceSubmittedById = suppliedEvidence ? actor.Id : null;
        payment.EvidenceSubmittedAt = suppliedEvidence ? DateTime.UtcNow : null;
        payment.ExecutionException = null;
        payment.ExecutionExceptionResolvedById = null;
        payment.ExecutionExceptionResolvedAt = null;
        payment.BusinessStatus = PaymentBusinessStatus.Paid;
        payment.ExecutionStatus = PaymentExecutionStatus.Paid;
        payment.ExecutedById = actor.Id;
        payment.PaidAt = DateTime.UtcNow;
        payment.UpdateTime = DateTime.UtcNow;
        if (payment.ExpenseClaim != null)
        {
            payment.ExpenseClaim.BusinessStatus = ExpenseClaimBusinessStatus.Paid;
            payment.ExpenseClaim.PaymentStatus = ExpensePaymentStatus.Paid;
            payment.ExpenseClaim.PaidById = actor.Id;
            payment.ExpenseClaim.PaidAt = DateTime.UtcNow;
            await projectFinanceService.ConvertExpenseClaimToActualAsync(payment.ExpenseClaim.Id, actor, cancellationToken);
        }
        else if (payment.Purpose == PaymentPurpose.PayableSettlement)
        {
            await TouchPaymentSettlementVersionAsync(payment, cancellationToken);
            foreach (var settlement in payment.Settlements.OrderBy(item => item.PayableId))
            {
                var payable = settlement.Payable ?? throw new InvalidOperationException("Payable no longer exists.");
                await TouchPayableVersionAsync(payable, cancellationToken);
                var settled = await dbContext.PaymentSettlements.Where(item =>
                        item.PayableId == payable.Id && item.Status == PaymentSettlementStatus.Settled)
                    .SumAsync(item => item.Amount, cancellationToken);
                var offsetSettled = await dbContext.SupplierAdvanceOffsets.Where(item =>
                        item.PayableId == payable.Id && item.Status == SupplierAdvanceOffsetStatus.Confirmed)
                    .SumAsync(item => item.Amount, cancellationToken);
                if (settled + offsetSettled + settlement.Amount > payable.OriginalAmount)
                    throw new InvalidOperationException("Payment would over-settle the payable.");
                settlement.Status = PaymentSettlementStatus.Settled;
                settlement.SettledAt = DateTime.UtcNow;
                payable.SettledAmount = settled + offsetSettled + settlement.Amount;
                payable.Status = payable.SettledAmount == payable.OriginalAmount ? PayableStatus.Settled : PayableStatus.PartiallySettled;
            }
        }
        else
        {
            await projectFinanceService.ConvertDirectPaymentToActualAsync(payment.Id, actor, cancellationToken);
        }
        auditService.Append("Payment", payment.Id.ToString(), "Paid", actor, metadata: new
        {
            transaction.Id,
            payment.Amount,
            payment.BankTransferReference,
            payment.RecipientBankNameSnapshot,
            payment.RecipientAccountNameSnapshot,
            payment.RecipientAccountLast4,
            HasPaymentVoucher = !string.IsNullOrWhiteSpace(payment.PaymentVoucherPath)
        });
        outboxService.Enqueue("PaymentPaid", new { payment.Id, payment.PaymentNo, TransactionId = transaction.Id, payment.Amount });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transactionScope != null) await transactionScope.CommitAsync(cancellationToken);
    }

    public async Task SubmitHistoricalEvidenceCorrectionAsync(
        Guid paymentId,
        string recipientBankName,
        string recipientAccountName,
        string recipientBankAccount,
        string bankTransferReference,
        string paymentVoucherPath,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(recipientBankName) || string.IsNullOrWhiteSpace(recipientAccountName) ||
            string.IsNullOrWhiteSpace(recipientBankAccount) || string.IsNullOrWhiteSpace(bankTransferReference))
            throw new InvalidOperationException("Recipient account details and bank transfer reference are required.");
        if (string.IsNullOrWhiteSpace(paymentVoucherPath))
            throw new InvalidOperationException("Upload the original payment voucher.");
        recipientBankName = recipientBankName.Trim();
        recipientAccountName = recipientAccountName.Trim();
        recipientBankAccount = recipientBankAccount.Trim();
        bankTransferReference = bankTransferReference.Trim();
        paymentVoucherPath = paymentVoucherPath.Trim();
        if (recipientBankName.Length > 200 || recipientAccountName.Length > 100 || recipientBankAccount.Length > 100 ||
            bankTransferReference.Length > 100 || paymentVoucherPath.Length > 500)
            throw new InvalidOperationException("Payment evidence exceeds the permitted length.");

        var payment = await dbContext.Payments.SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken)
            ?? throw new KeyNotFoundException("Payment not found.");
        if (payment.Purpose != PaymentPurpose.ExpenseClaim || payment.ExecutionStatus != PaymentExecutionStatus.Paid ||
            payment.EvidenceStatus != PaymentEvidenceStatus.Exception)
            throw new InvalidOperationException("Only paid employee reimbursements with an open payment-information exception can be corrected.");
        if (payment.RequestedById == actor.Id || payment.PayeeUserId == actor.Id)
            throw new InvalidOperationException("You cannot correct payment evidence for a payment that you requested or that is payable to you.");

        payment.RecipientBankNameSnapshot = recipientBankName;
        payment.RecipientAccountNameSnapshot = recipientAccountName;
        payment.RecipientBankAccountSnapshot = recipientBankAccount;
        payment.RecipientAccountLast4 = LastFour(recipientBankAccount);
        payment.BankTransferReference = bankTransferReference;
        payment.PaymentVoucherPath = paymentVoucherPath;
        payment.EvidenceStatus = PaymentEvidenceStatus.CorrectionSubmitted;
        payment.EvidenceSubmittedById = actor.Id;
        payment.EvidenceSubmittedAt = DateTime.UtcNow;
        payment.UpdateTime = DateTime.UtcNow;
        auditService.Append("Payment", payment.Id.ToString(), "HistoricalEvidenceCorrectionSubmitted", actor, metadata: new
        {
            payment.PaymentNo,
            payment.BankTransferReference,
            payment.RecipientBankNameSnapshot,
            payment.RecipientAccountNameSnapshot,
            payment.RecipientAccountLast4,
            HasPaymentVoucher = true
        });
        outboxService.Enqueue("PaymentEvidenceCorrectionSubmitted", new { payment.Id, payment.PaymentNo });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task VerifyHistoricalEvidenceCorrectionAsync(
        Guid paymentId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var payment = await dbContext.Payments.SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken)
            ?? throw new KeyNotFoundException("Payment not found.");
        if (payment.Purpose != PaymentPurpose.ExpenseClaim || payment.EvidenceStatus != PaymentEvidenceStatus.CorrectionSubmitted ||
            string.IsNullOrWhiteSpace(payment.RecipientBankNameSnapshot) ||
            string.IsNullOrWhiteSpace(payment.RecipientAccountNameSnapshot) ||
            string.IsNullOrWhiteSpace(payment.RecipientBankAccountSnapshot) ||
            string.IsNullOrWhiteSpace(payment.RecipientAccountLast4) ||
            string.IsNullOrWhiteSpace(payment.BankTransferReference) || string.IsNullOrWhiteSpace(payment.PaymentVoucherPath))
            throw new InvalidOperationException("A complete historical evidence correction must be submitted before finance verification.");
        if (payment.RequestedById == actor.Id || payment.PayeeUserId == actor.Id)
            throw new InvalidOperationException("You cannot verify payment evidence for a payment that you requested or that is payable to you.");

        payment.EvidenceStatus = PaymentEvidenceStatus.CorrectionVerified;
        payment.ExecutionException = null;
        payment.ExecutionExceptionResolvedById = actor.Id;
        payment.ExecutionExceptionResolvedAt = DateTime.UtcNow;
        payment.UpdateTime = DateTime.UtcNow;
        auditService.Append("Payment", payment.Id.ToString(), "HistoricalEvidenceCorrectionVerified", actor, metadata: new
        {
            payment.PaymentNo,
            payment.BankTransferReference,
            HasPaymentVoucher = true
        });
        outboxService.Enqueue("PaymentEvidenceCorrectionVerified", new { payment.Id, payment.PaymentNo });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string LastFour(string account)
    {
        var normalized = new string(account.Where(character => char.IsLetterOrDigit(character)).ToArray());
        return normalized.Length <= 4 ? normalized : normalized[^4..];
    }
}
