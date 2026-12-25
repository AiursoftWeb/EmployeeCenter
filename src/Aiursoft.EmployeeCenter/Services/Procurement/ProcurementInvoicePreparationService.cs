using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public class ProcurementInvoicePreparationService(EmployeeCenterDbContext db, StorageService storage, AuditService audit) : IScopedDependency
{
    public async Task<SupplierInvoicePreparation> PrepareAsync(Guid orderId, Guid attachmentId, string invoiceNumber,
        DateTime issueDate, decimal grossAmount, User actor, CancellationToken cancellationToken = default,
        bool isUatSimulation = false)
    {
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new InvalidOperationException("Purchase order not found.");
        if (order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted))
            throw new InvalidOperationException("The purchase order must be approved before preparing an invoice.");
        if (!await db.Suppliers.AnyAsync(s => s.Id == order.SupplierId && s.IsActive, cancellationToken))
            throw new InvalidOperationException("The purchase order supplier must be active.");
        if (order.Currency != "CNY")
            throw new InvalidOperationException("Supplier invoice preparation requires a CNY purchase order.");
        var number = invoiceNumber?.Trim().ToUpperInvariant() ?? string.Empty;
        if (number.Length is < 1 or > 100)
            throw new InvalidOperationException("Invoice number is required and cannot exceed 100 characters.");
        if (issueDate == default || issueDate.Date > DateTime.UtcNow.Date)
            throw new InvalidOperationException("Issue date is required and cannot be in the future.");
        if (grossAmount <= 0 || decimal.Round(grossAmount, 4) != grossAmount)
            throw new InvalidOperationException("Gross amount must be positive with at most four decimal places.");
        if (await db.SupplierInvoicePreparations.AnyAsync(i => i.SupplierId == order.SupplierId && i.InvoiceNumber == number, cancellationToken) ||
            await db.SupplierInvoices.AnyAsync(i => i.SupplierId == order.SupplierId && i.InvoiceNumber == number, cancellationToken))
            throw new InvalidOperationException("This supplier invoice number is already in use.");
        var preparedAmounts = await db.SupplierInvoicePreparations.AsNoTracking()
            .Where(i => i.PurchaseOrderId == orderId && !db.SupplierInvoices.Any(confirmed => confirmed.AttachmentId == i.AttachmentId))
            .Select(i => i.GrossAmount).ToListAsync(cancellationToken);
        var confirmedAmounts = await db.SupplierInvoices.AsNoTracking().Where(i => i.PurchaseOrderId == orderId)
            .Select(i => i.GrossAmount).ToListAsync(cancellationToken);
        if (preparedAmounts.Sum() + confirmedAmounts.Sum() + grossAmount > order.TotalAmount)
            throw new InvalidOperationException("Prepared and confirmed invoice amounts cannot exceed the purchase order total.");
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId, cancellationToken)
            ?? throw new InvalidOperationException("Invoice evidence not found.");
        var activeLinks = await db.AttachmentLinks.AsNoTracking().Where(link =>
            link.AttachmentId == attachmentId && link.RemovedAt == null).ToListAsync(cancellationToken);
        if (attachment.StorageArea != AttachmentStorageArea.Vault || attachment.DeletedAt != null ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected || attachment.Size <= 0 ||
            !ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName) ||
            await db.SupplierInvoicePreparations.AnyAsync(i => i.AttachmentId == attachmentId, cancellationToken) ||
            await db.SupplierInvoices.AnyAsync(i => i.AttachmentId == attachmentId, cancellationToken) ||
            await db.InvoiceDocuments.AnyAsync(i => i.PrimaryAttachmentId == attachmentId, cancellationToken) ||
            activeLinks.Count != 1 || activeLinks[0].OwnerType != AttachmentOwnerType.PurchaseOrder ||
            !Guid.TryParse(activeLinks[0].OwnerId, out var linkedOrderId) || linkedOrderId != orderId ||
            activeLinks[0].Category != AttachmentCategory.Invoice)
            throw new InvalidOperationException("Select unused Vault invoice evidence linked only to this purchase order.");
        if (await db.SupplierInvoicePreparations.AnyAsync(i => i.Attachment != null &&
                i.Attachment.Sha256 == attachment.Sha256 && i.Attachment.Size == attachment.Size, cancellationToken) ||
            await db.SupplierInvoices.AnyAsync(i => i.Attachment != null &&
                i.Attachment.Sha256 == attachment.Sha256 && i.Attachment.Size == attachment.Size, cancellationToken))
            throw new InvalidOperationException("A copy of this invoice evidence is already in use.");
        var path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
        if (!File.Exists(path) || new FileInfo(path).Length != attachment.Size)
            throw new InvalidOperationException("Invoice evidence is missing or has changed.");
        await using (var stream = File.OpenRead(path))
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            if (!string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Invoice evidence no longer matches its registered digest.");
        }
        var candidate = await db.SupplierInvoiceExtractions.AsNoTracking().SingleOrDefaultAsync(e =>
            e.PurchaseOrderId == orderId && e.AttachmentId == attachmentId, cancellationToken);
        if (candidate != null && candidate.Status == SupplierInvoiceExtractionStatus.Complete &&
            string.Equals(candidate.SourceSha256, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            var supplier = await db.Suppliers.AsNoTracking().SingleAsync(s => s.Id == order.SupplierId, cancellationToken);
            if (string.IsNullOrWhiteSpace(candidate.Seller) ||
                !string.Equals(candidate.Seller.Trim(), supplier.LegalName.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Extracted seller does not match the purchase order supplier; review the original invoice before manual preparation.");
            if (!string.Equals(candidate.Currency, order.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Extracted currency does not match the purchase order currency.");
            if (candidate.InvoiceNumber != number || candidate.IssueDate?.Date != issueDate.Date || candidate.GrossAmount != grossAmount)
                throw new InvalidOperationException("Prepared facts differ from the extracted candidate; review the original before proceeding.");
        }
        var preparation = new SupplierInvoicePreparation
        {
            PurchaseOrderId = order.Id, SupplierId = order.SupplierId, AttachmentId = attachmentId,
            InvoiceNumber = number, IssueDate = issueDate.Date, GrossAmount = grossAmount,
            Currency = order.Currency, PreparedById = actor.Id,
            IsUatSimulation = isUatSimulation
        };
        db.SupplierInvoicePreparations.Add(preparation);
        audit.Append("SupplierInvoicePreparation", preparation.Id.ToString(), "Prepared", actor,
            after: new { preparation.PurchaseOrderId, preparation.SupplierId, preparation.AttachmentId,
                preparation.InvoiceNumber, preparation.IssueDate, preparation.GrossAmount, preparation.Currency,
                preparation.IsUatSimulation });
        await db.SaveChangesAsync(cancellationToken);
        return preparation;
    }
}
