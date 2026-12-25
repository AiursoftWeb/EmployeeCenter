using System.Data;
using System.Data.Common;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Receipts;

public class ReceiptService(
    EmployeeCenterDbContext dbContext,
    DocumentSequenceService documentSequenceService,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService) : IScopedDependency
{
    public async Task<Receipt> CreateDraftAsync(
        int companyEntityId,
        int? customerId,
        int financeAccountId,
        decimal amount,
        string currency,
        DateTime receivedAt,
        string? bankReference,
        string? description,
        int? ledgerTransactionId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0) throw new InvalidOperationException("Receipt amount must be greater than zero.");
        var normalizedCurrency = await currencyService.NormalizeAndValidateAmountAsync(
            currency, amount, "Receipt amount", cancellationToken: cancellationToken);
        var account = await dbContext.FinanceAccounts.SingleOrDefaultAsync(item => item.Id == financeAccountId, cancellationToken)
            ?? throw new InvalidOperationException("Select an existing finance account.");
        if (account.CompanyEntityId != companyEntityId || account.IsArchived || account.AccountType != FinanceAccountType.Asset)
            throw new InvalidOperationException("Select an active asset account belonging to the company entity.");
        if (account.Currency != normalizedCurrency)
            throw new InvalidOperationException("Receipt currency must match the finance account currency.");
        if (!await dbContext.CompanyEntities.AnyAsync(item => item.Id == companyEntityId &&
                item.IsActive && item.CanOwnProjects, cancellationToken))
            throw new InvalidOperationException("Select an active company with the owning company role.");
        if (customerId.HasValue && !await dbContext.Customers.AnyAsync(item => item.Id == customerId && item.IsActive &&
                item.CompanyEntity != null && item.CompanyEntity.IsActive && item.CompanyEntity.CanBeCustomer, cancellationToken))
            throw new InvalidOperationException("Select an active company with the customer role.");
        if (ledgerTransactionId.HasValue)
            await ValidateLedgerTransactionAsync(
                ledgerTransactionId.Value,
                companyEntityId,
                financeAccountId,
                amount,
                normalizedCurrency,
                excludingReceiptId: null,
                cancellationToken);

        var receipt = new Receipt
        {
            ReceiptNo = await documentSequenceService.NextReceiptNoAsync(cancellationToken),
            CompanyEntityId = companyEntityId,
            CustomerId = customerId,
            FinanceAccountId = financeAccountId,
            Amount = amount,
            Currency = normalizedCurrency,
            ReceivedAt = receivedAt,
            BankReference = bankReference?.Trim(),
            Description = description?.Trim(),
            LedgerTransactionId = ledgerTransactionId,
            CreatedById = actor.Id
        };
        dbContext.Receipts.Add(receipt);
        auditService.Append("Receipt", receipt.Id.ToString(), "Created", actor, after: new
        {
            receipt.ReceiptNo,
            receipt.CompanyEntityId,
            receipt.CustomerId,
            receipt.FinanceAccountId,
            receipt.Amount,
            receipt.Currency,
            receipt.ReceivedAt,
            receipt.BankReference,
            receipt.LedgerTransactionId
        });
        outboxService.Enqueue("ReceiptCreated", new { receipt.Id, receipt.ReceiptNo, receipt.Amount, receipt.Currency });
        await dbContext.SaveChangesAsync(cancellationToken);
        return receipt;
    }

    public async Task<Transaction> CreateAndLinkLedgerTransactionAsync(
        Guid receiptId,
        int sourceAccountId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transactionScope = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

        var receipt = await dbContext.Receipts
            .SingleOrDefaultAsync(item => item.Id == receiptId, cancellationToken)
            ?? throw new KeyNotFoundException("Receipt not found.");
        await TouchLedgerPostingVersionAsync(receipt, cancellationToken);
        if (receipt.LedgerTransactionId.HasValue)
            throw new InvalidOperationException("The receipt already has a ledger transaction.");
        if (receipt.Status is not (ReceiptStatus.Draft or ReceiptStatus.PendingConfirmation or ReceiptStatus.Confirmed))
            throw new InvalidOperationException("Ledger transactions can only be added to draft, pending confirmation, or confirmed receipts.");

        var source = await dbContext.FinanceAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == sourceAccountId, cancellationToken)
            ?? throw new InvalidOperationException("Select an existing source account.");
        var destination = await dbContext.FinanceAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == receipt.FinanceAccountId, cancellationToken)
            ?? throw new InvalidOperationException("The receipt deposit account no longer exists.");
        if (source.CompanyEntityId != receipt.CompanyEntityId || source.Currency != receipt.Currency || source.IsArchived ||
            source.AccountType is not (FinanceAccountType.Income or FinanceAccountType.Asset))
            throw new InvalidOperationException("The source must be an active income or receivable asset account using the receipt currency and company entity.");
        if (destination.CompanyEntityId != receipt.CompanyEntityId || destination.Currency != receipt.Currency ||
            destination.IsArchived || destination.AccountType != FinanceAccountType.Asset)
            throw new InvalidOperationException("The receipt destination must be an active asset account using the receipt currency and company entity.");
        if (source.Id == destination.Id) throw new InvalidOperationException("Source and destination accounts must differ.");
        await currencyService.NormalizeAndValidateAmountAsync(
            receipt.Currency, receipt.Amount, "Receipt amount", cancellationToken: cancellationToken);

        var isLatePosting = receipt.Status == ReceiptStatus.Confirmed;
        var transaction = new Transaction
        {
            Description = $"Customer receipt {receipt.ReceiptNo}: {receipt.Description}",
            SourceAccountId = source.Id,
            DestinationAccountId = destination.Id,
            Amount = receipt.Amount,
            ExchangeRate = 1,
            TransactionTime = receipt.ReceivedAt
        };
        dbContext.Transactions.Add(transaction);
        await dbContext.SaveChangesAsync(cancellationToken);

        receipt.LedgerTransactionId = transaction.Id;
        receipt.UpdateTime = DateTime.UtcNow;
        auditService.Append("Receipt", receipt.Id.ToString(), "LedgerTransactionLinked", actor, metadata: new
        {
            TransactionId = transaction.Id,
            ReceiptStatus = receipt.Status.ToString(),
            IsLatePosting = isLatePosting
        });
        outboxService.Enqueue("ReceiptLedgerTransactionLinked", new
        {
            receipt.Id,
            TransactionId = transaction.Id,
            ReceiptStatus = receipt.Status.ToString(),
            IsLatePosting = isLatePosting
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transactionScope != null) await transactionScope.CommitAsync(cancellationToken);
        return transaction;
    }

    public async Task ConfirmAsync(Guid receiptId, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        var receipt = await dbContext.Receipts.Include(item => item.FinanceAccount)
            .SingleOrDefaultAsync(item => item.Id == receiptId, cancellationToken)
            ?? throw new KeyNotFoundException("Receipt not found.");
        if (receipt.Version != expectedVersion) throw new DbUpdateConcurrencyException("The receipt changed concurrently.");
        if (receipt.Status is not (ReceiptStatus.Draft or ReceiptStatus.PendingConfirmation))
            throw new InvalidOperationException("Only draft or pending receipts can be confirmed.");
        if (receipt.LedgerTransactionId.HasValue)
            await ValidateLedgerTransactionAsync(
                receipt.LedgerTransactionId.Value,
                receipt.CompanyEntityId,
                receipt.FinanceAccountId,
                receipt.Amount,
                receipt.Currency,
                receipt.Id,
                cancellationToken);
        receipt.Status = ReceiptStatus.Confirmed;
        receipt.ConfirmedById = actor.Id;
        receipt.ConfirmedAt = DateTime.UtcNow;
        receipt.UpdateTime = DateTime.UtcNow;
        auditService.Append("Receipt", receipt.Id.ToString(), "Confirmed", actor);
        outboxService.Enqueue("ReceiptConfirmed", new { receipt.Id, receipt.ReceiptNo, receipt.Amount, receipt.Currency });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task AllocateAsync(Guid receiptId, Guid receivableId, decimal amount, User actor, CancellationToken cancellationToken = default)
    {
        if (amount <= 0) throw new InvalidOperationException("Allocation amount must be greater than zero.");
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var receipt = await dbContext.Receipts.Include(item => item.Allocations)
            .SingleOrDefaultAsync(item => item.Id == receiptId, cancellationToken)
            ?? throw new KeyNotFoundException("Receipt not found.");
        var receivable = await dbContext.Receivables
            .Include(item => item.SalesInvoice)
            .SingleOrDefaultAsync(item => item.Id == receivableId, cancellationToken)
            ?? throw new KeyNotFoundException("Receivable not found.");
        if (receipt.Status != ReceiptStatus.Confirmed) throw new InvalidOperationException("Only confirmed receipts can be allocated.");
        if (receivable.Status is ReceivableStatus.Cancelled or ReceivableStatus.Settled) throw new InvalidOperationException("The receivable is not open for allocation.");
        if (receipt.Currency != receivable.Currency) throw new InvalidOperationException("Receipt and receivable currencies must match.");
        if (receivable.SalesInvoice?.SellerCompanyEntityId != receipt.CompanyEntityId)
            throw new InvalidOperationException("Receipt and receivable must belong to the same company entity.");
        if (receipt.CustomerId.HasValue && receipt.CustomerId != receivable.CustomerId)
            throw new InvalidOperationException("Receipt customer must match the receivable customer.");
        await currencyService.ValidateAmountScaleAsync(receipt.Currency, amount, "Receipt allocation", cancellationToken: cancellationToken);
        if (!receipt.CustomerId.HasValue)
        {
            receipt.CustomerId = receivable.CustomerId;
        }
        await TouchAllocationVersionsAsync(receipt, receivable, cancellationToken);
        var receiptAllocated = await dbContext.ReceiptAllocations.Where(item => item.ReceiptId == receiptId && item.Status == ReceiptAllocationStatus.Active)
            .SumAsync(item => item.Amount, cancellationToken);
        var receivableAllocated = await dbContext.ReceiptAllocations.Where(item => item.ReceivableId == receivableId && item.Status == ReceiptAllocationStatus.Active)
            .SumAsync(item => item.Amount, cancellationToken);
        if (receiptAllocated + amount > receipt.Amount) throw new InvalidOperationException("Allocation exceeds the unallocated receipt amount.");
        if (receivableAllocated + amount > receivable.OriginalAmount) throw new InvalidOperationException("Allocation exceeds the receivable balance.");
        var existing = await dbContext.ReceiptAllocations.SingleOrDefaultAsync(item =>
            item.ReceiptId == receiptId && item.ReceivableId == receivableId, cancellationToken);
        if (existing is { Status: ReceiptAllocationStatus.Active })
            throw new InvalidOperationException("This receipt is already actively allocated to the receivable.");
        if (existing == null)
        {
            dbContext.ReceiptAllocations.Add(new ReceiptAllocation
            {
                ReceiptId = receiptId,
                ReceivableId = receivableId,
                Amount = amount,
                AllocatedById = actor.Id,
                AllocatedByDisplayName = actor.DisplayName
            });
        }
        else
        {
            existing.Amount = amount;
            existing.Status = ReceiptAllocationStatus.Active;
            existing.CancelledAt = null;
            existing.AllocatedById = actor.Id;
            existing.AllocatedByDisplayName = actor.DisplayName;
        }
        receivable.SettledAmount = receivableAllocated + amount;
        receivable.Status = receivable.SettledAmount == receivable.OriginalAmount ? ReceivableStatus.Settled : ReceivableStatus.PartiallySettled;
        receipt.UpdateTime = DateTime.UtcNow;
        auditService.Append("Receipt", receipt.Id.ToString(), "Allocated", actor, metadata: new { ReceivableId = receivableId, Amount = amount });
        outboxService.Enqueue("ReceiptAllocated", new { receipt.Id, ReceivableId = receivableId, Amount = amount });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task CancelAllocationAsync(
        Guid receiptId,
        long allocationId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var allocation = await dbContext.ReceiptAllocations.Include(item => item.Receipt).Include(item => item.Receivable)
            .SingleOrDefaultAsync(item => item.Id == allocationId && item.ReceiptId == receiptId, cancellationToken)
            ?? throw new KeyNotFoundException("Receipt allocation not found.");
        if (allocation.Status != ReceiptAllocationStatus.Active) throw new InvalidOperationException("Only active allocations can be cancelled.");
        var receipt = allocation.Receipt!;
        var receivable = allocation.Receivable!;
        await TouchAllocationVersionsAsync(receipt, receivable, cancellationToken);
        allocation.Status = ReceiptAllocationStatus.Cancelled;
        allocation.CancelledAt = DateTime.UtcNow;
        receivable.SettledAmount -= allocation.Amount;
        receivable.Status = receivable.SettledAmount == 0 ? ReceivableStatus.Open : ReceivableStatus.PartiallySettled;
        receipt.UpdateTime = DateTime.UtcNow;
        auditService.Append("Receipt", receipt.Id.ToString(), "AllocationCancelled", actor, metadata: new { allocation.Id, allocation.ReceivableId, allocation.Amount });
        outboxService.Enqueue("ReceiptAllocationCancelled", new { receipt.Id, AllocationId = allocation.Id, allocation.Amount });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task ValidateLedgerTransactionAsync(
        int transactionId,
        int companyEntityId,
        int destinationAccountId,
        decimal amount,
        string currency,
        Guid? excludingReceiptId,
        CancellationToken cancellationToken)
    {
        if (await dbContext.Receipts.AnyAsync(item =>
                item.LedgerTransactionId == transactionId && item.Id != excludingReceiptId,
                cancellationToken))
            throw new InvalidOperationException("The ledger transaction is already linked to a receipt.");
        var transaction = await dbContext.Transactions.Include(item => item.SourceAccount).Include(item => item.DestinationAccount)
            .SingleOrDefaultAsync(item => item.Id == transactionId, cancellationToken)
            ?? throw new InvalidOperationException("Select an existing ledger transaction.");
        if (transaction.DestinationAccountId != destinationAccountId || transaction.DestinationAccount?.CompanyEntityId != companyEntityId)
            throw new InvalidOperationException("The ledger transaction destination must match the receipt account and company entity.");
        if (transaction.DestinationAccount.Currency != currency || transaction.Amount * transaction.ExchangeRate != amount)
            throw new InvalidOperationException("The ledger transaction amount and currency must match the receipt.");
    }

    private async Task TouchLedgerPostingVersionAsync(Receipt receipt, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            if (receipt.LedgerTransactionId.HasValue)
                throw new InvalidOperationException("The receipt already has a ledger transaction.");
            receipt.Version++;
            return;
        }

        var expectedVersion = receipt.Version;
        int updated;
        try
        {
            updated = await dbContext.Receipts
                .Where(item => item.Id == receipt.Id && item.Version == expectedVersion && item.LedgerTransactionId == null)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(item => item.Version, item => item.Version + 1),
                    cancellationToken);
        }
        catch (DbException exception) when (IsLockContention(exception))
        {
            throw new DbUpdateConcurrencyException("The receipt Ledger posting changed concurrently.", exception);
        }
        if (updated != 1)
        {
            var current = await dbContext.Receipts.AsNoTracking()
                .Where(item => item.Id == receipt.Id)
                .Select(item => new { item.LedgerTransactionId })
                .SingleOrDefaultAsync(cancellationToken);
            if (current == null) throw new KeyNotFoundException("Receipt not found.");
            if (current.LedgerTransactionId.HasValue)
                throw new InvalidOperationException("The receipt already has a ledger transaction.");
            throw new DbUpdateConcurrencyException("The receipt Ledger posting changed concurrently.");
        }
        SynchronizeVersion(dbContext.Entry(receipt).Property(item => item.Version), expectedVersion + 1);
        var lockedState = await dbContext.Receipts.AsNoTracking()
            .Where(item => item.Id == receipt.Id)
            .Select(item => new { item.LedgerTransactionId, item.Status })
            .SingleAsync(cancellationToken);
        receipt.LedgerTransactionId = lockedState.LedgerTransactionId;
        receipt.Status = lockedState.Status;
    }

    private static bool IsLockContention(DbException exception) =>
        exception.Message.Contains("locked", StringComparison.OrdinalIgnoreCase) ||
        exception.Message.Contains("busy", StringComparison.OrdinalIgnoreCase) ||
        exception.Message.Contains("deadlock", StringComparison.OrdinalIgnoreCase) ||
        exception.Message.Contains("lock wait timeout", StringComparison.OrdinalIgnoreCase);

    private async Task TouchAllocationVersionsAsync(Receipt receipt, Receivable receivable, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            receipt.AllocationVersion++;
            receivable.Version++;
            return;
        }
        var receiptUpdated = await dbContext.Receipts.Where(item => item.Id == receipt.Id && item.AllocationVersion == receipt.AllocationVersion)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.AllocationVersion, item => item.AllocationVersion + 1), cancellationToken);
        var receivableUpdated = await dbContext.Receivables.Where(item => item.Id == receivable.Id && item.Version == receivable.Version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1), cancellationToken);
        if (receiptUpdated != 1 || receivableUpdated != 1) throw new DbUpdateConcurrencyException("Receipt allocation balances changed concurrently.");
        SynchronizeVersion(dbContext.Entry(receipt).Property(item => item.AllocationVersion), receipt.AllocationVersion + 1);
        SynchronizeVersion(dbContext.Entry(receivable).Property(item => item.Version), receivable.Version + 1);
    }

    private static void SynchronizeVersion(Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry property, long value)
    {
        property.CurrentValue = value;
        property.OriginalValue = value;
        property.IsModified = false;
    }
}
