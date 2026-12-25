using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public partial class SupplierInvoiceService(EmployeeCenterDbContext db, StorageService storage, AuditService audit) : IScopedDependency
{
    public Task RequireForPayablePaymentAsync(Payment payment, CancellationToken cancellationToken = default) =>
        RequirePayableInvoiceCoverageAsync(db, payment, cancellationToken);

    internal static async Task RequirePayableInvoiceCoverageAsync(EmployeeCenterDbContext db, Payment payment, CancellationToken cancellationToken = default)
    {
        if (payment.Purpose != PaymentPurpose.PayableSettlement) return;
        var settlements = payment.Settlements.Where(s => s.Status != PaymentSettlementStatus.Cancelled).ToList();
        if (settlements.Count == 0)
            throw new InvalidOperationException("A payable payment must include payable settlements.");
        var payableIds = settlements.Select(s => s.PayableId).Distinct().ToArray();
        var payables = await db.Payables.AsNoTracking().Include(p => p.DeliveryAcceptance)
            .Where(p => payableIds.Contains(p.Id)).ToListAsync(cancellationToken);
        if (payables.Count != payableIds.Length)
            throw new InvalidOperationException("Payment payable no longer exists.");
        var byOrder = settlements.GroupBy(s => payables.Single(p => p.Id == s.PayableId).DeliveryAcceptance?.PurchaseOrderId
            ?? throw new InvalidOperationException("Payable has no purchase order."));
        foreach (var group in byOrder)
        {
            var order = await db.PurchaseOrders.AsNoTracking().SingleAsync(o => o.Id == group.Key, cancellationToken);
            if (await db.PurchaseContracts.AnyAsync(contract => contract.Id == order.PurchaseContractId &&
                    contract.RequiresOwnerConfirmation, cancellationToken) &&
                await db.SupplierPrepayments.AnyAsync(advance => advance.Status == SupplierPrepaymentStatus.Paid &&
                    advance.LedgerTransactionId != null && advance.Milestone!.PurchaseOrderId == group.Key &&
                    advance.Currency == order.Currency && advance.Amount > advance.OffsetAmount, cancellationToken))
                throw new InvalidOperationException("Confirm the available supplier advance offsets for this order before executing ordinary payable cash payment.");
            var invoices = await GetCoverageInvoices(db, order).ToListAsync(cancellationToken);
            var verifiedAmount = invoices.Sum(invoice => invoice.GrossAmount);
            var allPayableIds = await db.Payables.AsNoTracking().Where(p => p.DeliveryAcceptance!.PurchaseOrderId == group.Key)
                .Select(p => p.Id).ToListAsync(cancellationToken);
            var alreadyCommitted = await db.PaymentSettlements.AsNoTracking()
                .Where(s => allPayableIds.Contains(s.PayableId) && s.PaymentId != payment.Id &&
                    (s.Status == PaymentSettlementStatus.Reserved || s.Status == PaymentSettlementStatus.Settled))
                .Select(s => s.Amount).ToListAsync(cancellationToken);
            if (verifiedAmount < alreadyCommitted.Sum() + group.Sum(s => s.Amount))
                throw new InvalidOperationException($"Purchase order {order.OrderNo} lacks enough independently registered supplier invoices for this payable payment.");
        }
    }

    public static IQueryable<SupplierInvoice> GetCoverageInvoices(EmployeeCenterDbContext db, PurchaseOrder order) =>
        db.SupplierInvoices.AsNoTracking().Where(invoice => invoice.PurchaseOrderId == order.Id &&
            invoice.SupplierId == order.SupplierId && invoice.Currency == order.Currency &&
            !invoice.IsUatSimulation && invoice.RegisteredById != order.RequestedById && invoice.Attachment != null &&
            invoice.Attachment.StorageArea == AttachmentStorageArea.Vault && invoice.Attachment.DeletedAt == null &&
            invoice.Attachment.ScanStatus != AttachmentScanStatus.Rejected &&
            db.AttachmentLinks.Any(link => link.AttachmentId == invoice.AttachmentId &&
                link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.OwnerId == order.Id.ToString() &&
                link.Category == AttachmentCategory.Invoice && link.RemovedAt == null));

    public async Task<SupplierInvoicePdfFields> PreviewAsync(Attachment attachment, CancellationToken cancellationToken = default)
    {
        if (attachment.StorageArea != AttachmentStorageArea.Vault || attachment.DeletedAt != null ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected || attachment.Size <= 0 ||
            !string.Equals(Path.GetExtension(attachment.OriginalFileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(SupplierInvoicePdfExtractor.PendingMessage);
        var path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
        if (!File.Exists(path) || new FileInfo(path).Length != attachment.Size)
            throw new InvalidOperationException("Invoice evidence is missing or has changed.");
        await using (var stream = File.OpenRead(path))
        {
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken));
            if (!string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Invoice evidence no longer matches its registered digest.");
        }
        return await SupplierInvoicePdfExtractor.ExtractAsync(path, cancellationToken);
    }

    public async Task<SupplierInvoice> RegisterAsync(Guid orderId, int supplierId, string invoiceNumber,
        DateTime issueDate, decimal grossAmount, Guid attachmentId, string reviewNote, User actor,
        bool confirmed = false, CancellationToken cancellationToken = default)
    {
        var order = await db.PurchaseOrders.SingleOrDefaultAsync(item => item.Id == orderId, cancellationToken)
            ?? throw new InvalidOperationException("Purchase order not found.");
        if (order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted))
            throw new InvalidOperationException("The purchase order must be approved before registering an invoice.");
        if (actor.Id == order.RequestedById)
            throw new UnauthorizedAccessException("The purchase order requester cannot validate their own supplier invoice.");
        if (supplierId != order.SupplierId || !await db.Suppliers.AnyAsync(s => s.Id == supplierId && s.IsActive, cancellationToken))
            throw new InvalidOperationException("Invoice supplier must be the active supplier on this purchase order.");
        if (!confirmed) throw new InvalidOperationException("AP must review the original invoice and explicitly confirm it.");
        var number = invoiceNumber?.Trim().ToUpperInvariant() ?? string.Empty;
        if (number.Length is < 1 or > 100)
            throw new InvalidOperationException("Invoice number is required and cannot exceed 100 characters.");
        if (issueDate == default || issueDate.Date > DateTime.UtcNow.Date)
            throw new InvalidOperationException("Issue date is required and cannot be in the future.");
        if (grossAmount <= 0 || decimal.Round(grossAmount, 4) != grossAmount)
            throw new InvalidOperationException("Gross amount must be positive with at most four decimal places.");
        if (grossAmount > order.TotalAmount)
            throw new InvalidOperationException("Gross amount cannot exceed the purchase order total.");
        if (string.IsNullOrWhiteSpace(reviewNote) || reviewNote.Trim().Length is < 5 or > 500)
            throw new InvalidOperationException("Review note must describe what you checked (5–500 characters).");
        if (await db.SupplierInvoices.AnyAsync(i => i.SupplierId == supplierId && i.InvoiceNumber == number, cancellationToken))
            throw new InvalidOperationException("This supplier invoice number is already registered.");
        var existingAmounts = await db.SupplierInvoices.Where(i => i.PurchaseOrderId == orderId)
            .Select(i => i.GrossAmount).ToListAsync(cancellationToken);
        if (existingAmounts.Sum() + grossAmount > order.TotalAmount)
            throw new InvalidOperationException("Total registered invoice amount cannot exceed the purchase order total.");
        var attachment = await db.Attachments.SingleOrDefaultAsync(a => a.Id == attachmentId, cancellationToken)
            ?? throw new InvalidOperationException("Registered invoice evidence not found.");
        if (attachment.StorageArea != AttachmentStorageArea.Vault || attachment.DeletedAt != null ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected ||
            !await db.AttachmentLinks.AnyAsync(link =>
                link.AttachmentId == attachmentId && link.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                link.OwnerId == orderId.ToString() && link.Category == AttachmentCategory.Invoice &&
                link.RemovedAt == null, cancellationToken) ||
            attachment.Size <= 0 || !ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName) ||
            await db.SupplierInvoices.AnyAsync(i => i.AttachmentId == attachmentId, cancellationToken) ||
            await db.InvoiceDocuments.AnyAsync(i => i.PrimaryAttachmentId == attachmentId, cancellationToken) ||
            await db.AttachmentLinks.AnyAsync(link => link.AttachmentId == attachmentId && link.RemovedAt == null &&
                (link.OwnerType != AttachmentOwnerType.PurchaseOrder || link.OwnerId != orderId.ToString() ||
                 link.Category != AttachmentCategory.Invoice), cancellationToken))
            throw new InvalidOperationException("Select unverified, non-rejected Vault invoice evidence explicitly linked to this purchase order.");
        var path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
        if (!File.Exists(path) || new FileInfo(path).Length != attachment.Size)
            throw new InvalidOperationException("Invoice evidence is missing or has changed.");
        await using (var stream = File.OpenRead(path))
        {
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
            if (!string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Invoice evidence no longer matches its registered digest.");
        }
        var preparation = await db.SupplierInvoicePreparations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.PurchaseOrderId == orderId && item.AttachmentId == attachmentId,
                cancellationToken)
            ?? throw new InvalidOperationException("Procurement must prepare the selected invoice before AP review.");
        if (preparation.PreparedById == actor.Id)
            throw new UnauthorizedAccessException("The person preparing supplier invoice evidence cannot validate the same invoice.");
        if (preparation.SupplierId != supplierId || preparation.Currency != order.Currency ||
            !string.Equals(preparation.InvoiceNumber, number, StringComparison.OrdinalIgnoreCase) ||
            preparation.IssueDate.Date != issueDate.Date || preparation.GrossAmount != grossAmount)
            throw new InvalidOperationException("Prepared invoice facts no longer match this order or document.");
        var invoice = new SupplierInvoice
        {
            PurchaseOrderId = orderId, SupplierId = supplierId, InvoiceNumber = number, IssueDate = issueDate.Date,
            GrossAmount = grossAmount, Currency = order.Currency, AttachmentId = attachmentId,
            RegisteredById = actor.Id, ReviewNote = reviewNote.Trim(),
            IsUatSimulation = preparation.IsUatSimulation
        };
        db.SupplierInvoices.Add(invoice);
        audit.Append("SupplierInvoice", invoice.Id.ToString(), "RegisteredAfterHumanReview", actor,
            after: new { invoice.PurchaseOrderId, invoice.SupplierId, invoice.InvoiceNumber, invoice.IssueDate,
                invoice.GrossAmount, invoice.Currency, invoice.AttachmentId, invoice.ReviewNote,
                invoice.IsUatSimulation, VerificationMethod = "ManualOriginalReview" });
        await db.SaveChangesAsync(cancellationToken);
        return invoice;
    }
}
