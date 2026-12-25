using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.ProjectManagement;

public class DocumentSequenceService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    private const int MaxAttempts = 5;

    public Task<string> NextProjectCodeAsync(CancellationToken cancellationToken = default) =>
        NextAsync("Project", "PRJ", cancellationToken);

    public Task<string> NextExpenseClaimNoAsync(CancellationToken cancellationToken = default) =>
        NextAsync("ExpenseClaim", "EXP", cancellationToken);

    public Task<string> NextInvoiceApplicationNoAsync(CancellationToken cancellationToken = default) =>
        NextAsync("InvoiceApplication", "IA", cancellationToken);

    public Task<string> NextReceiptNoAsync(CancellationToken cancellationToken = default) =>
        NextAsync("Receipt", "RC", cancellationToken);

    public Task<string> NextPaymentNoAsync(CancellationToken cancellationToken = default) =>
        NextAsync("Payment", "PM", cancellationToken);

    public Task<string> NextPurchaseOrderNoAsync(CancellationToken cancellationToken = default) =>
        NextAsync("PurchaseOrder", "PO", cancellationToken);

    public Task<string> NextDeliveryAcceptanceNoAsync(CancellationToken cancellationToken = default) =>
        NextAsync("DeliveryAcceptance", "DA", cancellationToken);

    public Task<string> NextAssetTagAsync(CancellationToken cancellationToken = default) =>
        NextAsync("Asset", "ASM", cancellationToken);

    private async Task<string> NextAsync(string documentType, string prefix, CancellationToken cancellationToken)
    {
        var year = DateTime.UtcNow.Year;
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var sequence = await dbContext.DocumentSequences.SingleOrDefaultAsync(
                item => item.DocumentType == documentType && item.Year == year, cancellationToken);
            if (sequence == null)
            {
                sequence = new DocumentSequence { DocumentType = documentType, Year = year, CurrentValue = 1 };
                dbContext.DocumentSequences.Add(sequence);
            }
            else
            {
                sequence.CurrentValue = checked(sequence.CurrentValue + 1);
            }

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                return $"{prefix}-{year}-{sequence.CurrentValue:D4}";
            }
            catch (DbUpdateConcurrencyException exception) when (
                dbContext.Database.CurrentTransaction == null && attempt < MaxAttempts - 1 &&
                exception.Entries.Count > 0 && exception.Entries.All(entry => entry.Entity is DocumentSequence))
            {
                dbContext.Entry(sequence).State = EntityState.Detached;
            }
            catch (DbUpdateException exception) when (
                dbContext.Database.CurrentTransaction == null && attempt < MaxAttempts - 1 &&
                exception.Entries.Count > 0 && exception.Entries.All(entry => entry.Entity is DocumentSequence) &&
                dbContext.Entry(sequence).State == EntityState.Added)
            {
                dbContext.Entry(sequence).State = EntityState.Detached;
            }
        }
        throw new InvalidOperationException($"Unable to generate a unique {documentType} number.");
    }
}
