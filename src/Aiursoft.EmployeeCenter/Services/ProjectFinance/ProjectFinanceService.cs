using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.ProjectFinance;

public class ProjectFinanceService(
    EmployeeCenterDbContext dbContext,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService) : IScopedDependency
{
    public async Task<ProjectBudget> CreateAndActivateBudgetAsync(
        int projectId,
        decimal amount,
        DateTime effectiveFrom,
        string? reason,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (amount < 0) throw new InvalidOperationException("Budget amount cannot be negative.");
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var project = await dbContext.Projects.SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");
        if (project.Status is ProjectStatus.Closed or ProjectStatus.Cancelled)
            throw new InvalidOperationException("Closed or cancelled projects cannot receive new budgets.");
        await currencyService.NormalizeAndValidateAmountAsync(
            project.Currency, amount, "Budget amount", allowZero: true, cancellationToken: cancellationToken);
        await TouchProjectVersionAsync(project, cancellationToken);
        var current = await dbContext.ProjectBudgets
            .Include(item => item.Commitments)
            .SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Status == ProjectBudgetStatus.Active, cancellationToken);
        var activeCommitments = current?.Commitments
            .Where(item => item.Status == BudgetCommitmentStatus.Active)
            .ToList() ?? [];
        var activeKeys = activeCommitments
            .Select(item => (item.SourceType, item.SourceId, item.SourceLineId))
            .ToHashSet();
        var committedCostsWithoutCommitments = await dbContext.ProjectCosts
            .Where(item => item.ProjectId == projectId && item.Status == ProjectCostStatus.Committed)
            .ToListAsync(cancellationToken);
        committedCostsWithoutCommitments = committedCostsWithoutCommitments
            .Where(item => !activeKeys.Contains((item.SourceType.ToString(), item.SourceId, item.SourceLineId)))
            .ToList();
        var committedAmount = activeCommitments.Sum(item => item.Amount) +
                              committedCostsWithoutCommitments.Sum(item => item.Amount);
        var actualCosts = await dbContext.ProjectCosts
            .Where(item => item.ProjectId == projectId && item.Status == ProjectCostStatus.Actual)
            .SumAsync(item => item.Amount, cancellationToken);
        if (amount < committedAmount + actualCosts)
            throw new InvalidOperationException("The new budget cannot be less than existing commitments and actual costs.");
        if (current != null) current.Status = ProjectBudgetStatus.Closed;
        var versionNumber = (await dbContext.ProjectBudgets.Where(item => item.ProjectId == projectId).MaxAsync(item => (int?)item.VersionNumber, cancellationToken) ?? 0) + 1;
        var budget = new ProjectBudget
        {
            ProjectId = projectId,
            VersionNumber = versionNumber,
            Amount = amount,
            Currency = project.Currency,
            Status = ProjectBudgetStatus.Active,
            Reason = reason?.Trim(),
            CreatedById = actor.Id,
            EffectiveFrom = effectiveFrom.Date
        };
        dbContext.ProjectBudgets.Add(budget);
        foreach (var commitment in activeCommitments)
        {
            commitment.ProjectBudget = budget;
            commitment.ProjectBudgetId = budget.Id;
        }
        foreach (var cost in committedCostsWithoutCommitments)
        {
            budget.Commitments.Add(new ProjectBudgetCommitment
            {
                SourceType = cost.SourceType.ToString(),
                SourceId = cost.SourceId,
                SourceLineId = cost.SourceLineId,
                Amount = cost.Amount
            });
        }
        project.BudgetAmount = amount;
        project.UpdateTime = DateTime.UtcNow;
        auditService.Append("ProjectBudget", budget.Id.ToString(), "Activated", actor, after: new { projectId, versionNumber, amount, project.Currency });
        outboxService.Enqueue("ProjectBudgetActivated", new { budget.Id, projectId, versionNumber, amount });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return budget;
    }

    public async Task<(decimal Budget, decimal Committed, decimal Actual, decimal Available, bool Controlled)> GetBudgetSummaryAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        var budget = await dbContext.ProjectBudgets.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Status == ProjectBudgetStatus.Active, cancellationToken);
        var committed = budget == null ? 0 : await dbContext.ProjectBudgetCommitments.Where(item => item.ProjectBudgetId == budget.Id && item.Status == BudgetCommitmentStatus.Active).SumAsync(item => item.Amount, cancellationToken);
        var actual = await dbContext.ProjectCosts.Where(item => item.ProjectId == projectId && item.Status == ProjectCostStatus.Actual).SumAsync(item => item.Amount, cancellationToken);
        return budget == null
            ? (0, 0, actual, 0, false)
            : (budget.Amount, committed, actual, budget.Amount - committed - actual, true);
    }

    // Presence of this source is the opt-in marker; historical contracts are never backfilled.
    public Task<ProjectBudgetCommitment?> GetContractReservationAsync(Guid contractId, CancellationToken ct = default) =>
        dbContext.ProjectBudgetCommitments.SingleOrDefaultAsync(item =>
            item.SourceType == "PurchaseContract" && item.SourceId == contractId.ToString() && item.SourceLineId == "remaining", ct);

    public async Task<decimal> GetPurchaseOrderArrangementCreditAsync(Guid? contractId, int projectId, CancellationToken ct = default)
    {
        if (!contractId.HasValue || !await dbContext.PurchaseContracts.AnyAsync(
                item => item.Id == contractId && item.ProjectId == projectId, ct)) return 0;
        var reservation = await GetContractReservationAsync(contractId.Value, ct);
        return reservation?.Status == BudgetCommitmentStatus.Active ? reservation.Amount : 0;
    }

    public async Task ValidateNewPrepaymentDraftBudgetAsync(int projectId, decimal amount, string currency, CancellationToken ct = default)
    {
        var summary = await GetBudgetSummaryAsync(projectId, ct);
        if (!summary.Controlled)
            throw new InvalidOperationException("Activate a project budget before saving a procurement prepayment draft.");
        if (amount > summary.Available)
            throw new PrepaymentDraftBudgetException(summary.Available, amount, currency);
    }

    public async Task ReserveContractAsync(PurchaseContract contract, CancellationToken ct = default)
    {
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Arrangement reservation requires a transaction.");
        var project = await dbContext.Projects.SingleAsync(item => item.Id == contract.ProjectId, ct);
        if (project.Status != ProjectStatus.Active || project.OwningCompanyEntityId != contract.BuyerCompanyEntityId || project.Currency != contract.Currency)
            throw new InvalidOperationException("Purchase contracts require an active project and matching buyer and currency.");
        await currencyService.NormalizeAndValidateAmountAsync(contract.Currency, contract.ContractAmount, "Purchase commitment", cancellationToken: ct);
        var budget = await dbContext.ProjectBudgets.SingleOrDefaultAsync(item => item.ProjectId == project.Id && item.Status == ProjectBudgetStatus.Active, ct)
            ?? throw new InvalidOperationException("Activate a project budget before submitting a procurement prepayment arrangement.");
        var reservation = await GetContractReservationAsync(contract.Id, ct);
        // Drafts with historical orders cannot be silently opted into a different ledger policy.
        if (reservation == null && await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == contract.Id, ct))
            throw new InvalidOperationException("Historical arrangements with orders require explicit financial reconciliation before budget linkage.");
        var summary = await GetBudgetSummaryAsync(project.Id, ct);
        var existing = reservation?.Status == BudgetCommitmentStatus.Active ? reservation.Amount : 0;
        if (contract.ContractAmount - existing > summary.Available)
            throw new InvalidOperationException($"Project {project.Code} budget is insufficient.");
        await TouchProjectVersionAsync(project, ct);
        await TouchBudgetVersionAsync(budget, ct);
        if (reservation == null)
        {
            reservation = new ProjectBudgetCommitment { ProjectBudgetId = budget.Id, SourceType = "PurchaseContract", SourceId = contract.Id.ToString(), SourceLineId = "remaining" };
            dbContext.ProjectBudgetCommitments.Add(reservation);
        }
        reservation.ProjectBudgetId = budget.Id;
        reservation.Amount = contract.ContractAmount;
        reservation.Status = BudgetCommitmentStatus.Active;
        reservation.ReleasedAt = null;
    }

    public async Task ReleaseContractAsync(PurchaseContract contract, CancellationToken ct = default)
    {
        var reservation = await GetContractReservationAsync(contract.Id, ct);
        if (reservation?.Status != BudgetCommitmentStatus.Active) return;
        if (await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == contract.Id, ct))
            throw new InvalidOperationException("An arrangement with orders requires reconciliation before release.");
        var project = await dbContext.Projects.SingleAsync(item => item.Id == contract.ProjectId, ct);
        var budget = await dbContext.ProjectBudgets.SingleAsync(item => item.Id == reservation.ProjectBudgetId, ct);
        await TouchProjectVersionAsync(project, ct);
        await TouchBudgetVersionAsync(budget, ct);
        reservation.Status = BudgetCommitmentStatus.Released;
        reservation.ReleasedAt = DateTime.UtcNow;
    }

    public async Task CommitExpenseClaimAsync(
        ExpenseClaim claim,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var decimalPlaces = await currencyService.GetDecimalPlacesAsync(claim.ClaimCurrency, cancellationToken);
        var approvedItems = ExpenseClaimAmountCalculator.GetEffectiveApprovedItemAmounts(claim, decimalPlaces);
        var sourceGroups = approvedItems.Select(value => new
            {
                value.Item.PaymentMethod,
                CostObjectId = value.Item.ResolveOwningCostObjectId()
                    ?? throw new InvalidOperationException($"Expense item {value.Item.Sequence} has no single owning project."),
                Amount = value.Amount
            })
            .GroupBy(value => ExpensePaymentSourceCodes.IsCompanyPaid(value.PaymentMethod))
            .OrderBy(value => value.Key)
            .ToList();

        var lines = new List<CostCommitmentLine>();
        foreach (var sourceGroup in sourceGroups)
        {
            var sourceTotal = approvedItems.Where(value =>
                    ExpensePaymentSourceCodes.IsCompanyPaid(value.Item.PaymentMethod) == sourceGroup.Key)
                .Sum(value => value.Amount);
            if (sourceTotal <= 0) continue;
            var weights = sourceGroup.GroupBy(value => value.CostObjectId)
                .OrderBy(value => value.Key)
                .Select(value => new { CostObjectId = value.Key, Weight = value.Sum(line => line.Amount) })
                .ToList();
            lines.AddRange(ExpenseClaimAmountCalculator.AllocateAmount(weights, value => value.Weight, sourceTotal, decimalPlaces)
                .Select(value => new CostCommitmentLine(
                    value.Value.CostObjectId,
                    value.Amount,
                    ExpensePaymentSourceCodes.GetProjectCostSourceLineId(
                        value.Value.CostObjectId,
                        sourceGroup.Key ? ExpensePaymentSourceCodes.CompanyBankTransfer : ExpensePaymentSourceCodes.EmployeePersonalAdvance))));
        }
        await CommitCostsAsync(
            ProjectCostSourceType.ExpenseClaim,
            "ExpenseClaim",
            claim.Id.ToString(),
            claim.ClaimCurrency,
            claim.ApprovedAt ?? DateTime.UtcNow,
            lines,
            cancellationToken);
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "ProjectCostCommitted", actor, metadata: new
        {
            claim.ApprovedTotal,
            EmployeeReimbursement = approvedItems.Where(value => ExpensePaymentSourceCodes.IsEmployeeReimbursable(value.Item.PaymentMethod)).Sum(value => value.Amount),
            CompanyPaid = approvedItems.Where(value => ExpensePaymentSourceCodes.IsCompanyPaid(value.Item.PaymentMethod)).Sum(value => value.Amount)
        });
        outboxService.Enqueue("ExpenseClaimCostCommitted", new { claim.Id, claim.ClaimNo, claim.ApprovedTotal });
    }

    public async Task CommitDirectPaymentAsync(
        Payment payment,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var lines = payment.Allocations
            .OrderBy(allocation => allocation.CostObjectId)
            .Select(allocation => new CostCommitmentLine(allocation.CostObjectId, allocation.Amount))
            .ToList();
        await CommitCostsAsync(
            ProjectCostSourceType.DirectPayment,
            "DirectPayment",
            payment.Id.ToString(),
            payment.Currency,
            DateTime.UtcNow,
            lines,
            cancellationToken);
        auditService.Append("Payment", payment.Id.ToString(), "ProjectCostCommitted", actor);
        outboxService.Enqueue("PaymentCostCommitted", new { payment.Id, payment.PaymentNo });
    }

    public async Task ValidatePurchaseOrderBudgetAvailabilityAsync(
        PurchaseOrder order,
        CancellationToken cancellationToken = default)
    {
        var allocations = order.Lines.SelectMany(line => line.Allocations)
            .GroupBy(allocation => allocation.CostObjectId)
            .OrderBy(group => group.Key)
            .Select(group => new { CostObjectId = group.Key, Amount = group.Sum(allocation => allocation.Amount) })
            .ToList();
        if (allocations.Count == 0) throw new InvalidOperationException("At least one project cost allocation is required.");

        var costObjectIds = allocations.Select(allocation => allocation.CostObjectId).ToArray();
        var costObjects = await dbContext.CostObjects.AsNoTracking().Include(costObject => costObject.Project)
            .Where(costObject => costObjectIds.Contains(costObject.Id))
            .ToDictionaryAsync(costObject => costObject.Id, cancellationToken);
        if (costObjects.Count != costObjectIds.Length) throw new InvalidOperationException("One or more cost objects no longer exist.");

        foreach (var projectGroup in allocations.GroupBy(allocation => costObjects[allocation.CostObjectId].ProjectId!.Value).OrderBy(group => group.Key))
        {
            var project = costObjects[projectGroup.First().CostObjectId].Project
                ?? throw new InvalidOperationException("Cost object is not linked to a project.");
            if (project.Status != ProjectStatus.Active) throw new InvalidOperationException($"Project {project.Code} is not active.");
            if (projectGroup.Any(allocation => costObjects[allocation.CostObjectId].Currency != order.Currency))
                throw new InvalidOperationException($"Project {project.Code} budget currency must match {order.Currency}.");

            var summary = await GetBudgetSummaryAsync(project.Id, cancellationToken);
            var contractCredit = await GetPurchaseOrderArrangementCreditAsync(order.PurchaseContractId, project.Id, cancellationToken);
            var ownCredit = await dbContext.ProjectBudgetCommitments.Where(item => item.SourceType == "PurchaseOrder" &&
                item.SourceId == order.Id.ToString() && item.Status == BudgetCommitmentStatus.Active && item.ProjectBudget!.ProjectId == project.Id)
                .SumAsync(item => item.Amount, cancellationToken);
            if (summary.Controlled && projectGroup.Sum(allocation => allocation.Amount) > summary.Available + contractCredit + ownCredit)
                throw new InvalidOperationException($"Project {project.Code} budget is insufficient.");
        }
    }

    public async Task CommitPurchaseOrderAsync(
        PurchaseOrder order,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Purchase order budget commitment requires a transaction.");
        var lines = order.Lines.SelectMany(line => line.Allocations)
            .GroupBy(allocation => allocation.CostObjectId)
            .OrderBy(group => group.Key)
            .Select(group => new CostCommitmentLine(group.Key, group.Sum(allocation => allocation.Amount)))
            .ToList();
        var reservation = order.PurchaseContractId.HasValue ? await GetContractReservationAsync(order.PurchaseContractId.Value, cancellationToken) : null;
        if (reservation?.Status == BudgetCommitmentStatus.Active)
        {
            var contract = await dbContext.PurchaseContracts.SingleAsync(item => item.Id == order.PurchaseContractId, cancellationToken);
            if (contract.Status != PurchaseContractStatus.Active || contract.Currency != order.Currency || contract.BuyerCompanyEntityId != order.BuyerCompanyEntityId ||
                await dbContext.CostObjects.AnyAsync(item => lines.Select(line => line.CostObjectId).Contains(item.Id) && item.ProjectId != contract.ProjectId, cancellationToken))
                throw new InvalidOperationException("Order does not match its budget-linked arrangement.");
            if (await dbContext.DeliveryAcceptances.AnyAsync(item => item.PurchaseOrderId == order.Id && item.Status == DeliveryAcceptanceStatus.Accepted, cancellationToken))
                throw new InvalidOperationException("An actualized order cannot be recommitted; reconcile its financial records first.");
            var alreadyTransferred = await dbContext.ProjectBudgetCommitments.Where(item => item.SourceType == "PurchaseOrder" && item.SourceId == order.Id.ToString() && item.Status == BudgetCommitmentStatus.Active).SumAsync(item => item.Amount, cancellationToken);
            var transfer = lines.Sum(line => line.Amount) - alreadyTransferred;
            if (transfer < 0 || transfer > reservation.Amount) throw new InvalidOperationException("Order exceeds remaining arrangement commitment.");
            var project = await dbContext.Projects.SingleAsync(item => item.Id == contract.ProjectId, cancellationToken);
            var budget = await dbContext.ProjectBudgets.SingleAsync(item => item.Id == reservation.ProjectBudgetId, cancellationToken);
            await TouchProjectVersionAsync(project, cancellationToken);
            await TouchBudgetVersionAsync(budget, cancellationToken);
            reservation.Amount -= transfer;
            // Persist the credit inside the caller's transaction before the order budget check.
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        await CommitCostsAsync(
            ProjectCostSourceType.PurchaseOrder,
            "PurchaseOrder",
            order.Id.ToString(),
            order.Currency,
            DateTime.UtcNow,
            lines,
            cancellationToken);
        auditService.Append("PurchaseOrder", order.Id.ToString(), "ProjectCostCommitted", actor);
        outboxService.Enqueue("PurchaseOrderCostCommitted", new { order.Id, order.OrderNo, order.TotalAmount });
    }

    public async Task ReleasePurchaseOrderAsync(
        Guid purchaseOrderId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var costs = await dbContext.ProjectCosts.Where(item =>
                item.SourceType == ProjectCostSourceType.PurchaseOrder &&
                item.SourceId == purchaseOrderId.ToString() &&
                item.Status == ProjectCostStatus.Committed)
            .ToListAsync(cancellationToken);
        foreach (var cost in costs)
        {
            cost.Status = ProjectCostStatus.Reversed;
            cost.UpdateTime = DateTime.UtcNow;
        }
        var commitments = await dbContext.ProjectBudgetCommitments.Where(item =>
                item.SourceType == "PurchaseOrder" &&
                item.SourceId == purchaseOrderId.ToString() &&
                item.Status == BudgetCommitmentStatus.Active)
            .ToListAsync(cancellationToken);
        var order = await dbContext.PurchaseOrders.SingleAsync(item => item.Id == purchaseOrderId, cancellationToken);
        var reservation = order.PurchaseContractId.HasValue ? await GetContractReservationAsync(order.PurchaseContractId.Value, cancellationToken) : null;
        if (reservation?.Status == BudgetCommitmentStatus.Active && commitments.Count > 0)
        {
            var budget = await dbContext.ProjectBudgets.SingleAsync(item => item.Id == reservation.ProjectBudgetId, cancellationToken);
            var project = await dbContext.Projects.SingleAsync(item => item.Id == budget.ProjectId, cancellationToken);
            await TouchProjectVersionAsync(project, cancellationToken);
            await TouchBudgetVersionAsync(budget, cancellationToken);
            reservation.Amount += commitments.Sum(item => item.Amount);
        }
        foreach (var commitment in commitments)
        {
            commitment.Status = BudgetCommitmentStatus.Released;
            commitment.ReleasedAt = DateTime.UtcNow;
        }
        auditService.Append("PurchaseOrder", purchaseOrderId.ToString(), "ProjectCostReleased", actor);
        outboxService.Enqueue("PurchaseOrderCostReleased", new { PurchaseOrderId = purchaseOrderId });
    }

    public async Task RecordDeliveryAcceptanceCostsAsync(
        PurchaseOrder order,
        DeliveryAcceptance acceptance,
        decimal finalAcceptedAmount,
        IReadOnlyCollection<AcceptedPurchaseCostLine> acceptedLines,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (finalAcceptedAmount <= 0 || acceptedLines.Count == 0 || acceptedLines.Any(line => line.Amount <= 0) || acceptedLines.Sum(line => line.Amount) != finalAcceptedAmount)
            throw new InvalidOperationException("Accepted project cost allocations must equal the acceptance amount.");
        var groupedLines = acceptedLines.GroupBy(line => line.CostObjectId)
            .Select(group => new AcceptedPurchaseCostLine(group.Key, group.Sum(line => line.Amount)))
            .OrderBy(line => line.CostObjectId)
            .ToList();
        var costObjectIds = groupedLines.Select(line => line.CostObjectId).ToArray();
        var costObjects = await dbContext.CostObjects.Include(item => item.Project)
            .Where(item => costObjectIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        if (costObjects.Count != costObjectIds.Length) throw new InvalidOperationException("One or more accepted cost objects no longer exist.");

        var existingActualCount = await dbContext.ProjectCosts.CountAsync(item =>
            item.SourceType == ProjectCostSourceType.DeliveryAcceptance && item.SourceId == acceptance.Id.ToString(), cancellationToken);
        if (existingActualCount > 0)
        {
            if (existingActualCount == groupedLines.Count) return;
            throw new InvalidOperationException("The delivery acceptance cost projection is incomplete.");
        }

        foreach (var projectGroup in groupedLines.GroupBy(line => costObjects[line.CostObjectId].ProjectId!.Value).OrderBy(group => group.Key))
        {
            var project = costObjects[projectGroup.First().CostObjectId].Project
                ?? throw new InvalidOperationException("Accepted cost object is not linked to a project.");
            await TouchProjectVersionAsync(project, cancellationToken);
            var budget = await dbContext.ProjectBudgets.SingleOrDefaultAsync(item =>
                item.ProjectId == project.Id && item.Status == ProjectBudgetStatus.Active, cancellationToken);
            if (budget != null) await TouchBudgetVersionAsync(budget, cancellationToken);

            foreach (var line in projectGroup)
            {
                var costObject = costObjects[line.CostObjectId];
                if (costObject.Currency != order.Currency)
                    throw new InvalidOperationException("Accepted cost currency must match the purchase order.");
                var sourceLineId = line.CostObjectId.ToString();
                var committedCost = await dbContext.ProjectCosts.SingleOrDefaultAsync(item =>
                    item.SourceType == ProjectCostSourceType.PurchaseOrder &&
                    item.SourceId == order.Id.ToString() &&
                    item.SourceLineId == sourceLineId &&
                    item.Status == ProjectCostStatus.Committed,
                    cancellationToken) ?? throw new InvalidOperationException("The purchase order has insufficient committed project cost.");
                if (committedCost.Amount < line.Amount)
                    throw new InvalidOperationException("Delivery acceptance exceeds the committed project cost.");
                committedCost.Amount -= line.Amount;
                committedCost.BaseAmount -= line.Amount;
                committedCost.Status = committedCost.Amount == 0 ? ProjectCostStatus.ConvertedToActual : ProjectCostStatus.Committed;
                committedCost.UpdateTime = DateTime.UtcNow;

                if (budget != null)
                {
                    var commitment = await dbContext.ProjectBudgetCommitments.SingleOrDefaultAsync(item =>
                        item.SourceType == "PurchaseOrder" &&
                        item.SourceId == order.Id.ToString() &&
                        item.SourceLineId == sourceLineId &&
                        item.Status == BudgetCommitmentStatus.Active,
                        cancellationToken) ?? throw new InvalidOperationException("The purchase order budget commitment is missing.");
                    if (commitment.Amount < line.Amount)
                        throw new InvalidOperationException("Delivery acceptance exceeds the purchase order budget commitment.");
                    commitment.Amount -= line.Amount;
                    if (commitment.Amount == 0)
                    {
                        commitment.Status = BudgetCommitmentStatus.ConvertedToActual;
                        commitment.ReleasedAt = DateTime.UtcNow;
                    }
                }

                dbContext.ProjectCosts.Add(new ProjectCost
                {
                    ProjectId = project.Id,
                    CostObjectId = line.CostObjectId,
                    SourceType = ProjectCostSourceType.DeliveryAcceptance,
                    SourceId = acceptance.Id.ToString(),
                    SourceLineId = sourceLineId,
                    Amount = line.Amount,
                    Currency = order.Currency,
                    BaseAmount = line.Amount,
                    BaseCurrency = order.Currency,
                    ExchangeRate = 1,
                    CostDate = acceptance.AcceptedAt,
                    Status = ProjectCostStatus.Actual
                });
            }
        }
        auditService.Append("DeliveryAcceptance", acceptance.Id.ToString(), "ProjectCostActualized", actor, metadata: new { FinalAcceptedAmount = finalAcceptedAmount });
        outboxService.Enqueue("DeliveryAcceptanceCostActualized", new { acceptance.Id, acceptance.PurchaseOrderId, FinalAcceptedAmount = finalAcceptedAmount });
    }

    private async Task CommitCostsAsync(
        ProjectCostSourceType sourceType,
        string commitmentSourceType,
        string sourceId,
        string currency,
        DateTime costDate,
        IReadOnlyCollection<CostCommitmentLine> lines,
        CancellationToken cancellationToken)
    {
        if (lines.Count == 0) throw new InvalidOperationException("At least one project cost allocation is required.");
        var costObjectIds = lines.Select(line => line.CostObjectId).Distinct().ToArray();
        var costObjects = await dbContext.CostObjects
            .Include(costObject => costObject.Project)
            .Where(costObject => costObjectIds.Contains(costObject.Id))
            .ToDictionaryAsync(costObject => costObject.Id, cancellationToken);
        if (costObjects.Count != costObjectIds.Length) throw new InvalidOperationException("One or more cost objects no longer exist.");

        var pending = new List<PendingCostLine>();
        foreach (var line in lines)
        {
            if (line.Amount <= 0) throw new InvalidOperationException("Project cost amounts must be greater than zero.");
            var costObject = costObjects[line.CostObjectId];
            var project = costObject.Project ?? throw new InvalidOperationException("Cost object is not linked to a project.");
            if (project.Status != ProjectStatus.Active) throw new InvalidOperationException($"Project {project.Code} is not active.");
            if (costObject.Currency != currency) throw new InvalidOperationException($"Project {project.Code} budget currency must match {currency}.");
            var sourceLineId = line.SourceLineId ?? costObject.Id.ToString();
            var cost = await dbContext.ProjectCosts.SingleOrDefaultAsync(item =>
                item.SourceType == sourceType && item.SourceId == sourceId && item.SourceLineId == sourceLineId,
                cancellationToken);
            var commitment = await dbContext.ProjectBudgetCommitments.SingleOrDefaultAsync(item =>
                item.SourceType == commitmentSourceType && item.SourceId == sourceId && item.SourceLineId == sourceLineId,
                cancellationToken);
            if (cost?.Status == ProjectCostStatus.Actual)
            {
                continue;
            }
            pending.Add(new PendingCostLine(costObject, line.Amount, sourceLineId, cost, commitment));
        }

        foreach (var projectGroup in pending.GroupBy(line => line.CostObject.ProjectId!.Value).OrderBy(group => group.Key))
        {
            var project = projectGroup.First().CostObject.Project!;
            var budget = await dbContext.ProjectBudgets.SingleOrDefaultAsync(item =>
                item.ProjectId == project.Id && item.Status == ProjectBudgetStatus.Active,
                cancellationToken);
            if (budget != null)
            {
                var summary = await GetBudgetSummaryAsync(project.Id, cancellationToken);
                var additionalCommitment = projectGroup.Sum(line =>
                    line.Amount - (line.Commitment?.Status == BudgetCommitmentStatus.Active
                        ? line.Commitment.Amount
                        : 0));
                if (additionalCommitment > summary.Available)
                    throw new InvalidOperationException($"Project {project.Code} budget is insufficient.");
            }
            await TouchProjectVersionAsync(project, cancellationToken);
            if (budget != null) await TouchBudgetVersionAsync(budget, cancellationToken);

            foreach (var line in projectGroup)
            {
                if (budget != null)
                {
                    if (line.Commitment == null)
                    {
                        dbContext.ProjectBudgetCommitments.Add(new ProjectBudgetCommitment
                        {
                            ProjectBudgetId = budget.Id,
                            SourceType = commitmentSourceType,
                            SourceId = sourceId,
                            SourceLineId = line.SourceLineId,
                            Amount = line.Amount
                        });
                    }
                    else
                    {
                        line.Commitment.ProjectBudgetId = budget.Id;
                        line.Commitment.Amount = line.Amount;
                        line.Commitment.Status = BudgetCommitmentStatus.Active;
                        line.Commitment.ReleasedAt = null;
                    }
                }
                if (line.Cost == null)
                {
                    dbContext.ProjectCosts.Add(new ProjectCost
                    {
                        ProjectId = project.Id,
                        CostObjectId = line.CostObject.Id,
                        SourceType = sourceType,
                        SourceId = sourceId,
                        SourceLineId = line.SourceLineId,
                        Amount = line.Amount,
                        Currency = currency,
                        BaseAmount = line.Amount,
                        BaseCurrency = currency,
                        ExchangeRate = 1,
                        CostDate = costDate,
                        Status = ProjectCostStatus.Committed
                    });
                }
                else
                {
                    line.Cost.Amount = line.Amount;
                    line.Cost.BaseAmount = line.Amount;
                    line.Cost.CostDate = costDate;
                    line.Cost.Status = ProjectCostStatus.Committed;
                    line.Cost.UpdateTime = DateTime.UtcNow;
                }
            }
        }
    }

    public async Task ReleaseDirectPaymentAsync(
        Guid paymentId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var costs = await dbContext.ProjectCosts.Where(item =>
                item.SourceType == ProjectCostSourceType.DirectPayment &&
                item.SourceId == paymentId.ToString() &&
                item.Status == ProjectCostStatus.Committed)
            .ToListAsync(cancellationToken);
        foreach (var cost in costs)
        {
            cost.Status = ProjectCostStatus.Reversed;
            cost.UpdateTime = DateTime.UtcNow;
        }
        var commitments = await dbContext.ProjectBudgetCommitments.Where(item =>
                item.SourceType == "DirectPayment" &&
                item.SourceId == paymentId.ToString() &&
                item.Status == BudgetCommitmentStatus.Active)
            .ToListAsync(cancellationToken);
        foreach (var commitment in commitments)
        {
            commitment.Status = BudgetCommitmentStatus.Released;
            commitment.ReleasedAt = DateTime.UtcNow;
        }
        auditService.Append("Payment", paymentId.ToString(), "ProjectCostReleased", actor);
        outboxService.Enqueue("PaymentCostReleased", new { PaymentId = paymentId });
    }

    public async Task ConvertDirectPaymentToActualAsync(
        Guid paymentId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var costs = await dbContext.ProjectCosts.Where(item =>
                item.SourceType == ProjectCostSourceType.DirectPayment &&
                item.SourceId == paymentId.ToString() &&
                item.Status == ProjectCostStatus.Committed)
            .ToListAsync(cancellationToken);
        foreach (var cost in costs)
        {
            cost.Status = ProjectCostStatus.Actual;
            cost.UpdateTime = DateTime.UtcNow;
        }
        var commitments = await dbContext.ProjectBudgetCommitments.Where(item =>
                item.SourceType == "DirectPayment" &&
                item.SourceId == paymentId.ToString() &&
                item.Status == BudgetCommitmentStatus.Active)
            .ToListAsync(cancellationToken);
        foreach (var commitment in commitments)
        {
            commitment.Status = BudgetCommitmentStatus.ConvertedToActual;
            commitment.ReleasedAt = DateTime.UtcNow;
        }
        auditService.Append("Payment", paymentId.ToString(), "ProjectCostActualized", actor);
        outboxService.Enqueue("PaymentCostActualized", new { PaymentId = paymentId });
    }

    public async Task ConvertCompanyPaidExpenseClaimToActualAsync(
        Guid claimId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await ConvertExpenseClaimToActualAsync(claimId, actor, companyPaid: true, cancellationToken);
    }

    public async Task ConvertExpenseClaimToActualAsync(
        Guid claimId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await ConvertExpenseClaimToActualAsync(claimId, actor, companyPaid: false, cancellationToken);
    }

    private async Task ConvertExpenseClaimToActualAsync(
        Guid claimId,
        User actor,
        bool companyPaid,
        CancellationToken cancellationToken)
    {
        var sourceSuffix = companyPaid ? $":{ExpensePaymentSourceCodes.CompanyBankTransfer}" : null;
        var sourceId = claimId.ToString();
        var persistedCosts = await dbContext.ProjectCosts.Where(item =>
                item.SourceType == ProjectCostSourceType.ExpenseClaim &&
                item.SourceId == sourceId &&
                item.Status == ProjectCostStatus.Committed)
            .ToListAsync(cancellationToken);
        var costs = dbContext.ChangeTracker.Entries<ProjectCost>()
            .Where(entry => entry.State != EntityState.Deleted)
            .Select(entry => entry.Entity)
            .Concat(persistedCosts)
            .DistinctBy(item => item.Id)
            .Where(item => item.SourceType == ProjectCostSourceType.ExpenseClaim &&
                           item.SourceId == sourceId &&
                           item.Status == ProjectCostStatus.Committed &&
                           (companyPaid
                               ? item.SourceLineId.EndsWith(sourceSuffix!, StringComparison.Ordinal)
                               : !ExpensePaymentSourceCodes.IsCompanyPaidProjectCostSourceLine(item.SourceLineId)))
            .ToList();
        if (costs.Count == 0) return;
        foreach (var cost in costs)
        {
            cost.Status = ProjectCostStatus.Actual;
            cost.UpdateTime = DateTime.UtcNow;
        }
        var sourceLineIds = costs.Select(item => item.SourceLineId).ToHashSet();
        var persistedCommitments = await dbContext.ProjectBudgetCommitments.Where(item =>
                item.SourceType == "ExpenseClaim" &&
                item.SourceId == sourceId &&
                item.Status == BudgetCommitmentStatus.Active)
            .ToListAsync(cancellationToken);
        var commitments = dbContext.ChangeTracker.Entries<ProjectBudgetCommitment>()
            .Where(entry => entry.State != EntityState.Deleted)
            .Select(entry => entry.Entity)
            .Concat(persistedCommitments)
            .DistinctBy(item => item.Id)
            .Where(item => item.SourceType == "ExpenseClaim" &&
                           item.SourceId == sourceId &&
                           item.Status == BudgetCommitmentStatus.Active &&
                           sourceLineIds.Contains(item.SourceLineId));
        foreach (var commitment in commitments)
        {
            commitment.Status = BudgetCommitmentStatus.ConvertedToActual;
            commitment.ReleasedAt = DateTime.UtcNow;
        }
        var bucket = companyPaid ? ExpensePaymentSourceCodes.CompanyBankTransfer : ExpensePaymentSourceCodes.EmployeePersonalAdvance;
        var amount = costs.Sum(item => item.Amount);
        auditService.Append("ExpenseClaim", claimId.ToString(), "ProjectCostActualized", actor, metadata: new
        {
            PaymentSource = bucket,
            Amount = amount
        });
        outboxService.Enqueue("ExpenseClaimCostActualized", new { ClaimId = claimId, PaymentSource = bucket, Amount = amount });
    }

    public sealed record AcceptedPurchaseCostLine(int CostObjectId, decimal Amount);

    private sealed record CostCommitmentLine(int CostObjectId, decimal Amount, string? SourceLineId = null);

    private sealed record PendingCostLine(
        CostObject CostObject,
        decimal Amount,
        string SourceLineId,
        ProjectCost? Cost,
        ProjectBudgetCommitment? Commitment);

    private async Task TouchProjectVersionAsync(Project project, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            project.Version++;
            return;
        }
        var expected = project.Version;
        var updated = await dbContext.Projects
            .Where(item => item.Id == project.Id && item.Version == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1), cancellationToken);
        if (updated != 1) throw new DbUpdateConcurrencyException("The project finance state changed concurrently.");
        var property = dbContext.Entry(project).Property(item => item.Version);
        property.CurrentValue = expected + 1;
        property.OriginalValue = expected + 1;
        property.IsModified = false;
    }

    private async Task TouchBudgetVersionAsync(ProjectBudget budget, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational()) { budget.FinancialVersion++; return; }
        var expected = budget.FinancialVersion;
        var updated = await dbContext.ProjectBudgets.Where(item =>
                item.Id == budget.Id &&
                item.Status == ProjectBudgetStatus.Active &&
                item.FinancialVersion == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.FinancialVersion, item => item.FinancialVersion + 1), cancellationToken);
        if (updated != 1) throw new DbUpdateConcurrencyException("The project budget changed concurrently.");
        var property = dbContext.Entry(budget).Property(item => item.FinancialVersion);
        property.CurrentValue = expected + 1; property.OriginalValue = expected + 1; property.IsModified = false;
    }
}
