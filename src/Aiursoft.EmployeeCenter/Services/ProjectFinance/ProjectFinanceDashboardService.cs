using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.ProjectFinance;

public class ProjectFinanceDashboardService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public async Task<ProjectFinanceDashboard> GetAsync(int projectId, CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var asOfTime = DateTime.UtcNow;
        var project = await dbContext.Projects.AsNoTracking()
            .Where(item => item.Id == projectId)
            .Select(item => new { item.Id, item.Currency })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");
        var currency = project.Currency;

        var contractRecords = await dbContext.SalesContracts.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.Status == SalesContractStatus.Active && item.Currency == currency)
            .OrderByDescending(item => item.SignedAt)
            .Select(item => new { item.Id, item.ContractNo, item.Name, item.ContractAmount, item.TaxRate, item.TaxIncluded, item.Currency, item.SignedAt })
            .ToListAsync(cancellationToken);
        var contracts = contractRecords.Select(item => new ProjectContractFinanceLine(
            item.Id,
            item.ContractNo,
            item.Name,
            item.TaxIncluded
                ? item.ContractAmount
                : decimal.Round(item.ContractAmount * (1 + item.TaxRate), 4, MidpointRounding.AwayFromZero),
            item.Currency,
            item.SignedAt)).ToList();

        var invoices = await dbContext.SalesInvoices.AsNoTracking()
            .Where(item => item.SalesContract!.ProjectId == projectId && item.Status == SalesInvoiceStatus.Issued && item.Currency == currency)
            .OrderByDescending(item => item.InvoiceDate)
            .Select(item => new ProjectInvoiceFinanceLine(
                item.Id,
                item.InvoiceApplicationId,
                item.InvoiceNo,
                item.NetAmount,
                item.TaxAmount,
                item.GrossAmount,
                item.Currency,
                item.InvoiceDate,
                item.DueDate))
            .ToListAsync(cancellationToken);

        var redAdjustedInvoices = await dbContext.SalesInvoices.AsNoTracking()
            .Where(item => item.SalesContract!.ProjectId == projectId &&
                           item.Status == SalesInvoiceStatus.RedAdjusted &&
                           item.Currency == currency)
            .OrderByDescending(item => item.InvoiceDate)
            .Select(item => new ProjectInvoiceFinanceLine(
                item.Id,
                item.InvoiceApplicationId,
                item.InvoiceNo,
                item.NetAmount,
                item.TaxAmount,
                item.GrossAmount,
                item.Currency,
                item.InvoiceDate,
                item.DueDate))
            .ToListAsync(cancellationToken);

        var receivables = await dbContext.Receivables.AsNoTracking()
            .Where(item => item.ProjectId == projectId &&
                           item.Status != ReceivableStatus.Cancelled &&
                           item.Currency == currency &&
                           item.SalesInvoice!.Status == SalesInvoiceStatus.Issued)
            .OrderBy(item => item.DueDate)
            .Select(item => new ProjectReceivableFinanceLine(
                item.Id,
                item.SalesInvoice!.InvoiceApplicationId,
                item.SalesInvoice.InvoiceNo,
                item.OriginalAmount,
                item.SettledAmount,
                item.OriginalAmount > item.SettledAmount ? item.OriginalAmount - item.SettledAmount : 0,
                item.Currency,
                item.DueDate,
                item.Status))
            .ToListAsync(cancellationToken);

        var receiptAllocations = await dbContext.ReceiptAllocations.AsNoTracking()
            .Where(item =>
                item.Receivable!.ProjectId == projectId &&
                item.Receivable.Currency == currency &&
                item.Receivable.SalesInvoice!.Status == SalesInvoiceStatus.Issued &&
                item.Status == ReceiptAllocationStatus.Active &&
                item.Receipt!.Status == ReceiptStatus.Confirmed &&
                item.Receipt.Currency == currency)
            .OrderByDescending(item => item.Receipt!.ReceivedAt)
            .Select(item => new ProjectReceiptFinanceLine(
                item.Id,
                item.ReceiptId,
                item.Receipt!.ReceiptNo,
                item.Receivable!.SalesInvoice!.InvoiceNo,
                item.Amount,
                item.Receipt.Currency,
                item.Receipt.ReceivedAt,
                item.Receipt.LedgerTransactionId != null))
            .ToListAsync(cancellationToken);

        var payableRecords = await dbContext.Payables.AsNoTracking()
            .Where(item => item.Currency == currency && item.Status != PayableStatus.Cancelled &&
                           item.DeliveryAcceptance!.PurchaseOrder!.Lines.Any(line =>
                               line.Allocations.Any(allocation => allocation.CostObject!.ProjectId == projectId)))
            .OrderBy(item => item.DueDate)
            .Select(item => new
            {
                item.Id,
                item.DeliveryAcceptanceId,
                item.DeliveryAcceptance!.AcceptanceNo,
                SupplierName = item.Supplier!.LegalName,
                item.OriginalAmount,
                item.SettledAmount,
                item.Currency,
                item.DueDate,
                item.Status
            })
            .ToListAsync(cancellationToken);
        var acceptanceSourceIds = payableRecords.Select(item => item.DeliveryAcceptanceId.ToString()).ToArray();
        var acceptanceCosts = await dbContext.ProjectCosts.AsNoTracking()
            .Where(item => item.SourceType == ProjectCostSourceType.DeliveryAcceptance &&
                           item.Status == ProjectCostStatus.Actual &&
                           acceptanceSourceIds.Contains(item.SourceId))
            .OrderBy(item => item.CostObjectId)
            .Select(item => new { item.SourceId, item.ProjectId, item.CostObjectId, item.Amount })
            .ToListAsync(cancellationToken);
        var payables = payableRecords.Select(payable =>
        {
            var costs = acceptanceCosts.Where(cost => cost.SourceId == payable.DeliveryAcceptanceId.ToString()).ToList();
            var projectOriginal = costs.Where(cost => cost.ProjectId == projectId).Sum(cost => cost.Amount);
            var settledShares = AllocateByCost(payable.SettledAmount, payable.OriginalAmount, costs.Select(cost => (cost.CostObjectId, cost.ProjectId, cost.Amount)).ToList());
            var projectSettled = settledShares.Where(share => share.ProjectId == projectId).Sum(share => share.Amount);
            return new ProjectPayableFinanceLine(
                payable.Id,
                payable.AcceptanceNo,
                payable.SupplierName,
                projectOriginal,
                projectSettled,
                projectOriginal - projectSettled,
                payable.Currency,
                payable.DueDate,
                payable.Status);
        }).ToList();

        var paymentAllocations = await dbContext.PaymentAllocations.AsNoTracking()
            .Where(item =>
                item.CostObject!.ProjectId == projectId &&
                item.Payment!.Currency == currency &&
                item.Payment.ApprovalStatus == PaymentApprovalStatus.Approved &&
                ((item.Payment.BusinessStatus == PaymentBusinessStatus.Approved &&
                  item.Payment.ExecutionStatus == PaymentExecutionStatus.Pending &&
                  item.Payment.LedgerTransactionId == null) ||
                 (item.Payment.BusinessStatus == PaymentBusinessStatus.Processing &&
                  item.Payment.ExecutionStatus == PaymentExecutionStatus.Processing &&
                  item.Payment.LedgerTransactionId == null) ||
                 (item.Payment.BusinessStatus == PaymentBusinessStatus.Paid &&
                  item.Payment.ExecutionStatus == PaymentExecutionStatus.Paid &&
                  item.Payment.LedgerTransactionId != null)))
            .OrderByDescending(item => item.Payment!.CreationTime)
            .Select(item => new ProjectPaymentFinanceLine(
                item.Id,
                item.PaymentId,
                item.Payment!.PaymentNo,
                item.Payment.PayeeDisplayName ?? string.Empty,
                item.Amount,
                item.Payment.Currency,
                item.Payment.BusinessStatus,
                item.Payment.PaidAt))
            .ToListAsync(cancellationToken);

        var costs = await dbContext.ProjectCosts.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.Currency == currency &&
                           item.Status != ProjectCostStatus.Reversed && item.Status != ProjectCostStatus.ConvertedToActual)
            .Include(item => item.CostObject)
            .OrderByDescending(item => item.CostDate)
            .Select(item => new ProjectCostFinanceLine(
                item.Id,
                item.SourceType.ToString(),
                item.SourceId,
                item.CostObject!.Name,
                item.Amount,
                item.Currency,
                item.Status,
                item.CostDate))
            .ToListAsync(cancellationToken);

        var budgets = await dbContext.ProjectBudgets.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.Currency == currency)
            .OrderByDescending(item => item.VersionNumber)
            .Select(item => new ProjectBudgetFinanceLine(
                item.Id, item.VersionNumber, item.Amount, item.Currency, item.Status, item.EffectiveFrom, item.Reason))
            .ToListAsync(cancellationToken);
        var activeBudget = budgets.SingleOrDefault(item => item.Status == ProjectBudgetStatus.Active);
        var commitments = await dbContext.ProjectBudgetCommitments.AsNoTracking()
            .Where(item => item.ProjectBudget!.ProjectId == projectId && item.ProjectBudget.Currency == currency)
            .OrderByDescending(item => item.CreationTime)
            .Select(item => new ProjectBudgetCommitmentFinanceLine(
                item.Id,
                item.ProjectBudget!.VersionNumber,
                item.SourceType,
                item.SourceId,
                item.Amount,
                item.Status,
                item.CreationTime))
            .ToListAsync(cancellationToken);
        var committedBudget = activeBudget == null
            ? 0
            : commitments.Where(item => item.BudgetVersionNumber == activeBudget.VersionNumber && item.Status == BudgetCommitmentStatus.Active)
                .Sum(item => item.Amount);

        var actualCost = costs.Where(item => item.Status == ProjectCostStatus.Actual).Sum(item => item.Amount);
        var committedCost = costs.Where(item => item.Status == ProjectCostStatus.Committed).Sum(item => item.Amount);
        var issuedNet = invoices.Sum(item => item.NetAmount);
        var issuedGross = invoices.Sum(item => item.GrossAmount);
        var cashReceived = receiptAllocations.Sum(item => item.Amount);
        var pendingPayment = paymentAllocations
            .Where(item => item.Status is PaymentBusinessStatus.Approved or PaymentBusinessStatus.Processing)
            .Sum(item => item.Amount);
        // Approved order line allocations are frozen; offset ledger entries are not cash payments.
        var paidAdvances = await dbContext.SupplierPrepayments.AsNoTracking()
            .Where(item => item.Status == SupplierPrepaymentStatus.Paid && item.LedgerTransactionId != null &&
                item.Currency == currency && item.Milestone!.PurchaseOrder!.Lines
                    .Any(line => line.Allocations.Any(allocation => allocation.CostObject!.ProjectId == projectId)))
            .Select(item => new
            {
                item.Amount,
                Allocations = item.Milestone!.PurchaseOrder!.Lines.SelectMany(line => line.Allocations)
                    .Select(allocation => new { allocation.Amount, allocation.CostObject!.ProjectId }).ToList()
            }).ToListAsync(cancellationToken);
        var advanceCashPaid = paidAdvances.Sum(advance =>
        {
            var total = advance.Allocations.Sum(allocation => allocation.Amount);
            return total > 0
                ? advance.Amount * advance.Allocations.Where(allocation => allocation.ProjectId == projectId)
                    .Sum(allocation => allocation.Amount) / total
                : 0;
        });
        var cashPaid = paymentAllocations
            .Where(item => item.Status == PaymentBusinessStatus.Paid)
            .Sum(item => item.Amount) + advanceCashPaid;
        var budgetAmount = activeBudget?.Amount ?? 0;
        var budgetUsed = committedBudget + actualCost;
        var margin = issuedNet - actualCost;

        var dashboard = new ProjectFinanceDashboard
        {
            Currency = currency,
            AsOfTime = asOfTime,
            ActiveContractGross = decimal.Round(contracts.Sum(item => item.GrossAmount), 4, MidpointRounding.AwayFromZero),
            IssuedInvoiceNet = issuedNet,
            IssuedInvoiceGross = issuedGross,
            OutstandingReceivable = receivables.Sum(item => item.OutstandingAmount),
            CashReceived = cashReceived,
            LedgerLinkedCashReceived = receiptAllocations.Where(item => item.IsLedgerLinked).Sum(item => item.Amount),
            Budget = budgetAmount,
            BudgetCommitted = committedBudget,
            CommittedCost = committedCost,
            ActualCost = actualCost,
            BudgetAvailable = activeBudget == null ? 0 : budgetAmount - budgetUsed,
            BudgetControlled = activeBudget != null,
            BudgetUtilizationPercent = activeBudget == null || budgetAmount == 0 ? null : decimal.Round(budgetUsed / budgetAmount * 100, 2),
            OutstandingPayable = payables.Sum(item => item.OutstandingAmount),
            PendingPayment = pendingPayment,
            CashPaid = cashPaid,
            InvoiceBasisGrossMargin = margin,
            InvoiceBasisGrossMarginPercent = issuedNet == 0 ? null : decimal.Round(margin / issuedNet * 100, 2),
            CashNetFlow = cashReceived - cashPaid,
            RedAdjustedInvoiceCount = redAdjustedInvoices.Count,
            Budgets = budgets,
            Commitments = commitments,
            Contracts = contracts,
            Invoices = invoices,
            RedAdjustedInvoices = redAdjustedInvoices,
            Receivables = receivables,
            Receipts = receiptAllocations,
            Payables = payables,
            Payments = paymentAllocations,
            Costs = costs,
            CurrencyWarnings = await CurrencyWarningsAsync(projectId, currency, cancellationToken)
        };
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return dashboard;
    }

    private static IReadOnlyList<(int CostObjectId, int ProjectId, decimal Amount)> AllocateByCost(
        decimal amount,
        decimal originalAmount,
        IReadOnlyList<(int CostObjectId, int ProjectId, decimal Amount)> costs)
    {
        if (amount == 0 || originalAmount <= 0 || costs.Count == 0) return [];
        var result = costs.OrderBy(cost => cost.CostObjectId).Select(cost =>
            (cost.CostObjectId, cost.ProjectId, Amount: decimal.Round(amount * cost.Amount / originalAmount, 4, MidpointRounding.AwayFromZero))).ToList();
        var difference = amount - result.Sum(item => item.Amount);
        var last = result[^1];
        result[^1] = (last.CostObjectId, last.ProjectId, last.Amount + difference);
        return result;
    }

    private async Task<IReadOnlyList<ProjectFinanceCurrencyWarning>> CurrencyWarningsAsync(
        int projectId,
        string currency,
        CancellationToken cancellationToken)
    {
        var warnings = new List<ProjectFinanceCurrencyWarning>();
        var foreignContracts = await dbContext.SalesContracts.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.Status == SalesContractStatus.Active && item.Currency != currency)
            .Select(item => new { item.Currency, item.ContractAmount, item.TaxRate, item.TaxIncluded })
            .ToListAsync(cancellationToken);
        warnings.AddRange(foreignContracts
            .GroupBy(item => item.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning(
                "ActiveContract",
                group.Key,
                group.Count(),
                group.Sum(item => item.TaxIncluded
                    ? item.ContractAmount
                    : decimal.Round(item.ContractAmount * (1 + item.TaxRate), 4, MidpointRounding.AwayFromZero)))));
        warnings.AddRange(await dbContext.SalesInvoices.AsNoTracking()
            .Where(item => item.SalesContract!.ProjectId == projectId && item.Status == SalesInvoiceStatus.Issued && item.Currency != currency)
            .GroupBy(item => item.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning("IssuedInvoice", group.Key, group.Count(), group.Sum(item => item.GrossAmount)))
            .ToListAsync(cancellationToken));
        warnings.AddRange(await dbContext.SalesInvoices.AsNoTracking()
            .Where(item => item.SalesContract!.ProjectId == projectId && item.Status == SalesInvoiceStatus.RedAdjusted && item.Currency != currency)
            .GroupBy(item => item.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning("RedAdjustedInvoice", group.Key, group.Count(), group.Sum(item => item.GrossAmount)))
            .ToListAsync(cancellationToken));
        warnings.AddRange(await dbContext.Receivables.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.Status != ReceivableStatus.Cancelled && item.SalesInvoice!.Status == SalesInvoiceStatus.Issued && item.Currency != currency)
            .GroupBy(item => item.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning("Receivable", group.Key, group.Count(), group.Sum(item => item.OriginalAmount - item.SettledAmount)))
            .ToListAsync(cancellationToken));
        warnings.AddRange(await dbContext.ReceiptAllocations.AsNoTracking()
            .Where(item => item.Receivable!.ProjectId == projectId &&
                           item.Receivable.SalesInvoice!.Status == SalesInvoiceStatus.Issued &&
                           item.Status == ReceiptAllocationStatus.Active &&
                           item.Receipt!.Status == ReceiptStatus.Confirmed &&
                           item.Receipt.Currency != currency)
            .GroupBy(item => item.Receipt!.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning("ReceiptAllocation", group.Key, group.Count(), group.Sum(item => item.Amount)))
            .ToListAsync(cancellationToken));
        warnings.AddRange(await dbContext.ProjectCosts.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.Status != ProjectCostStatus.Reversed &&
                           item.Status != ProjectCostStatus.ConvertedToActual && item.Currency != currency)
            .GroupBy(item => item.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning("ProjectCost", group.Key, group.Count(), group.Sum(item => item.Amount)))
            .ToListAsync(cancellationToken));
        warnings.AddRange(await dbContext.PaymentAllocations.AsNoTracking()
            .Where(item => item.CostObject!.ProjectId == projectId &&
                           item.Payment!.Currency != currency &&
                           item.Payment.ApprovalStatus == PaymentApprovalStatus.Approved &&
                           ((item.Payment.BusinessStatus == PaymentBusinessStatus.Approved &&
                             item.Payment.ExecutionStatus == PaymentExecutionStatus.Pending &&
                             item.Payment.LedgerTransactionId == null) ||
                            (item.Payment.BusinessStatus == PaymentBusinessStatus.Processing &&
                             item.Payment.ExecutionStatus == PaymentExecutionStatus.Processing &&
                             item.Payment.LedgerTransactionId == null) ||
                            (item.Payment.BusinessStatus == PaymentBusinessStatus.Paid &&
                             item.Payment.ExecutionStatus == PaymentExecutionStatus.Paid &&
                             item.Payment.LedgerTransactionId != null)))
            .GroupBy(item => item.Payment!.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning("PaymentAllocation", group.Key, group.Count(), group.Sum(item => item.Amount)))
            .ToListAsync(cancellationToken));
        warnings.AddRange(await dbContext.ProjectBudgets.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.Status == ProjectBudgetStatus.Active && item.Currency != currency)
            .GroupBy(item => item.Currency)
            .Select(group => new ProjectFinanceCurrencyWarning("ActiveBudget", group.Key, group.Count(), group.Sum(item => item.Amount)))
            .ToListAsync(cancellationToken));
        return warnings;
    }
}
