using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public sealed record PurchaseOrderInvoiceSummary(decimal RegisteredAmount, decimal PreparedAmount,
    bool CanPrepare, bool CanReview, bool HasPendingReview);

public class PurchaseOrderInvoiceSummaryService(EmployeeCenterDbContext db, StorageService storage) : IScopedDependency
{
    public async Task<PurchaseOrderInvoiceSummary> GetAsync(PurchaseOrder order, string userId,
        bool canPrepare, bool canReview, CancellationToken cancellationToken = default)
    {
        var registered = await SupplierInvoiceService.GetCoverageInvoices(db, order).ToListAsync(cancellationToken);
        var preparations = await db.SupplierInvoicePreparations.AsNoTracking().Include(item => item.Attachment)
            .Where(item => item.PurchaseOrderId == order.Id && item.SupplierId == order.SupplierId &&
                item.Currency == order.Currency && !item.IsUatSimulation && item.GrossAmount > 0 &&
                !db.SupplierInvoices.Any(invoice => invoice.AttachmentId == item.AttachmentId) &&
                item.Attachment != null && item.Attachment.StorageArea == AttachmentStorageArea.Vault &&
                item.Attachment.DeletedAt == null && item.Attachment.ScanStatus != AttachmentScanStatus.Rejected &&
                item.Attachment.Size > 0 &&
                db.AttachmentLinks.Any(link => link.AttachmentId == item.AttachmentId &&
                    link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.OwnerId == order.Id.ToString() &&
                    link.Category == AttachmentCategory.Invoice && link.RemovedAt == null) &&
                !db.AttachmentLinks.Any(link => link.AttachmentId == item.AttachmentId && link.RemovedAt == null &&
                    (link.OwnerType != AttachmentOwnerType.PurchaseOrder || link.OwnerId != order.Id.ToString() ||
                     link.Category != AttachmentCategory.Invoice)))
            .ToListAsync(cancellationToken);
        var valid = new List<SupplierInvoicePreparation>();
        foreach (var item in preparations)
        {
            var attachment = item.Attachment!;
            if (!ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName)) continue;
            try
            {
                var path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
                if (!File.Exists(path) || new FileInfo(path).Length != attachment.Size) continue;
                await using var file = File.OpenRead(path);
                if (string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)),
                        attachment.Sha256, StringComparison.OrdinalIgnoreCase)) valid.Add(item);
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException) { }
        }
        var registeredAmount = registered.Sum(item => item.GrossAmount);
        var preparedAmount = valid.Sum(item => item.GrossAmount);
        var pendingReview = valid.Count > 0;
        return new PurchaseOrderInvoiceSummary(registeredAmount, preparedAmount,
            canPrepare && order.Currency == "CNY" && registeredAmount + preparedAmount < order.TotalAmount,
            canReview && order.RequestedById != userId && valid.Any(item => item.PreparedById != userId), pendingReview);
    }
}
