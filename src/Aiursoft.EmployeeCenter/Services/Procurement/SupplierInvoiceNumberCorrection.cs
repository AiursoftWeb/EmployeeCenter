using System.Data;
using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public partial class SupplierInvoiceService
{
    public async Task RequireNumberCorrectionEligibleAsync(SupplierInvoice invoice, User actor,
        CancellationToken ct = default)
    {
        var order = await db.PurchaseOrders.AsNoTracking().SingleAsync(o => o.Id == invoice.PurchaseOrderId, ct);
        var preparation = await db.SupplierInvoicePreparations.AsNoTracking().SingleOrDefaultAsync(p =>
            p.PurchaseOrderId == order.Id && p.AttachmentId == invoice.AttachmentId, ct);
        if (actor.Id == order.RequestedById || preparation?.PreparedById == actor.Id)
            throw new UnauthorizedAccessException("采购申请人及该发票准备人不能更正发票号码，请由独立财务复核。");
        if (order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted) ||
            preparation == null || preparation.SupplierId != invoice.SupplierId || order.SupplierId != invoice.SupplierId ||
            preparation.InvoiceNumber != invoice.InvoiceNumber || preparation.GrossAmount != invoice.GrossAmount ||
            preparation.IssueDate != invoice.IssueDate || preparation.Currency != invoice.Currency ||
            preparation.IsUatSimulation != invoice.IsUatSimulation)
            throw new InvalidOperationException("订单或原准备记录不一致，不能自助更正。");

        // Invoice coverage is pooled per order; settlements consume the whole order's evidence, not a specific invoice row.
        var payables = db.Payables.Where(p => p.DeliveryAcceptance!.PurchaseOrderId == order.Id);
        var costIds = db.PurchaseOrderAllocations.Where(a => a.PurchaseOrderLine!.PurchaseOrderId == order.Id).Select(a => a.CostObjectId);
        if (await payables.AnyAsync(p => p.SettledAmount != 0 || p.Status == PayableStatus.PartiallySettled || p.Status == PayableStatus.Settled, ct) ||
            await db.PaymentSettlements.AnyAsync(s => payables.Select(p => p.Id).Contains(s.PayableId) &&
                (s.Status != PaymentSettlementStatus.Cancelled || s.Payment!.LedgerTransactionId != null || s.Payment.PaidAt != null ||
                 s.Payment.ApprovalStatus == PaymentApprovalStatus.Pending || s.Payment.ApprovalStatus == PaymentApprovalStatus.Approved ||
                 s.Payment.ExecutionStatus != PaymentExecutionStatus.NotStarted ||
                 s.Payment.BusinessStatus == PaymentBusinessStatus.Approval || s.Payment.BusinessStatus == PaymentBusinessStatus.Approved ||
                 s.Payment.BusinessStatus == PaymentBusinessStatus.Processing || s.Payment.BusinessStatus == PaymentBusinessStatus.Paid), ct) ||
            await db.PaymentAllocations.AnyAsync(a => costIds.Contains(a.CostObjectId) && a.Payment!.SupplierId == invoice.SupplierId &&
                a.Payment.CompanyEntityId == order.BuyerCompanyEntityId && a.Payment.Currency == invoice.Currency &&
                (a.Payment.BusinessStatus == PaymentBusinessStatus.Approval || a.Payment.BusinessStatus == PaymentBusinessStatus.Approved ||
                 a.Payment.BusinessStatus == PaymentBusinessStatus.Processing || a.Payment.BusinessStatus == PaymentBusinessStatus.Paid ||
                 a.Payment.ApprovalStatus == PaymentApprovalStatus.Pending || a.Payment.ApprovalStatus == PaymentApprovalStatus.Approved ||
                 a.Payment.ExecutionStatus != PaymentExecutionStatus.NotStarted || a.Payment.LedgerTransactionId != null || a.Payment.PaidAt != null), ct) ||
            await db.SupplierPrepayments.AnyAsync(p => p.Milestone!.PurchaseOrderId == order.Id &&
                ((p.Milestone.RequiresInvoiceBeforePayment && p.Status != SupplierPrepaymentStatus.Rejected) ||
                 p.Status == SupplierPrepaymentStatus.Paid || p.PaidAt != null || p.LedgerTransactionId != null || p.OffsetAmount != 0), ct) ||
            await db.SupplierAdvanceOffsets.AnyAsync(o => payables.Select(p => p.Id).Contains(o.PayableId) &&
                (o.Status != SupplierAdvanceOffsetStatus.Rejected || o.LedgerTransactionId != null), ct))
            throw new InvalidOperationException("该订单发票已关联付款、预付款或结算使用，禁止自助更正号码。");

        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == invoice.AttachmentId, ct);
        var links = await db.AttachmentLinks.AsNoTracking().Where(l => l.AttachmentId == invoice.AttachmentId && l.RemovedAt == null).ToListAsync(ct);
        if (attachment == null || attachment.StorageArea != AttachmentStorageArea.Vault || attachment.DeletedAt != null ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected || attachment.Size <= 0 ||
            !ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName) || links.Count != 1 ||
            links[0].OwnerType != AttachmentOwnerType.PurchaseOrder || links[0].Category != AttachmentCategory.Invoice ||
            !Guid.TryParse(links[0].OwnerId, out var linkedOrder) || linkedOrder != order.Id)
            throw new InvalidOperationException("原始发票附件或有效订单链接缺失，不能更正。");
        var path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
        if (!File.Exists(path) || new FileInfo(path).Length != attachment.Size)
            throw new InvalidOperationException("原始发票文件缺失或大小已改变，不能更正。");
        await using var stream = File.OpenRead(path);
        if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)), attachment.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("原始发票文件摘要不匹配，不能更正。");
    }

    public async Task CorrectNumberAsync(Guid invoiceId, long expectedOrderVersion, string expectedNumber,
        string newNumber, string reason, bool reviewedOriginal, User actor, CancellationToken ct = default)
    {
        if (!reviewedOriginal) throw new InvalidOperationException("请重新打开原始发票，核对后明确确认。");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length is < 5 or > 500)
            throw new InvalidOperationException("请填写更正原因（5–500 字符）。");
        var number = newNumber?.Trim().ToUpperInvariant() ?? string.Empty;
        var normalized = InvoiceDuplicateService.Normalize(number);
        if (number.Length is < 1 or > 100 || string.IsNullOrEmpty(normalized))
            throw new InvalidOperationException("请手工填写原票上的正确号码（1–100 字符），不得从文件名或 OCR 推断。");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var invoice = await db.SupplierInvoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId, ct)
            ?? throw new InvalidOperationException("发票登记不存在。");
        var order = await db.PurchaseOrders.SingleAsync(o => o.Id == invoice.PurchaseOrderId, ct);
        if (order.Version != expectedOrderVersion || invoice.InvoiceNumber != expectedNumber)
            throw new InvalidOperationException("记录已变更，请刷新页面重新核对后更正。");
        if (number == invoice.InvoiceNumber) throw new InvalidOperationException("新号码不能与原号码相同。");
        await RequireNumberCorrectionEligibleAsync(invoice, actor, ct);
        var preparation = await db.SupplierInvoicePreparations.AsNoTracking().SingleAsync(p => p.AttachmentId == invoice.AttachmentId, ct);
        var numbers = await db.SupplierInvoices.AsNoTracking().Where(i => i.SupplierId == invoice.SupplierId && i.Id != invoice.Id).Select(i => i.InvoiceNumber).ToListAsync(ct);
        numbers.AddRange(await db.SupplierInvoicePreparations.AsNoTracking().Where(p => p.SupplierId == invoice.SupplierId && p.Id != preparation.Id).Select(p => p.InvoiceNumber).ToListAsync(ct));
        var attachment = await db.Attachments.AsNoTracking().SingleAsync(a => a.Id == invoice.AttachmentId, ct);
        var documents = await db.InvoiceDocuments.AsNoTracking().Select(d => new { d.InvoiceNumber, d.PrimaryAttachmentId, d.FileSha256 }).ToListAsync(ct);
        if (await db.SupplierInvoices.AnyAsync(i => i.Id != invoice.Id && i.Attachment != null &&
                i.Attachment.Sha256 == attachment.Sha256 && i.Attachment.Size == attachment.Size, ct) ||
            await db.SupplierInvoicePreparations.AnyAsync(p => p.Id != preparation.Id && p.Attachment != null &&
                p.Attachment.Sha256 == attachment.Sha256 && p.Attachment.Size == attachment.Size, ct) ||
            numbers.Any(n => InvoiceDuplicateService.Normalize(n) == normalized) ||
            documents.Any(d => InvoiceDuplicateService.Normalize(d.InvoiceNumber) == normalized ||
                d.PrimaryAttachmentId == attachment.Id || string.Equals(d.FileSha256, attachment.Sha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("号码或原始文件已在其他发票登记/报销/开票记录中使用，请先核查重复。");

        // Existing order Version is the page token and ABA guard; no new schema column is needed.
        order.Version++;
        await db.SaveChangesAsync(ct);
        if (await db.SupplierInvoices.Where(i => i.Id == invoice.Id && i.InvoiceNumber == expectedNumber)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.InvoiceNumber, number), ct) != 1 ||
            await db.SupplierInvoicePreparations.Where(p => p.Id == preparation.Id && p.InvoiceNumber == expectedNumber)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.InvoiceNumber, number), ct) != 1)
            throw new DbUpdateConcurrencyException("记录已变更，请刷新页面。");
        var correlation = Guid.NewGuid().ToString();
        audit.Append("SupplierInvoice", invoice.Id.ToString(), "InvoiceNumberCorrected", actor,
            before: new { invoice.InvoiceNumber }, after: new { InvoiceNumber = number },
            metadata: new { Reason = reason.Trim(), ReviewedOriginal = true, invoice.PurchaseOrderId, invoice.AttachmentId, attachment.Sha256 }, correlationId: correlation);
        audit.Append("SupplierInvoicePreparation", preparation.Id.ToString(), "InvoiceNumberCorrectedByFinance", actor,
            before: new { preparation.InvoiceNumber, preparation.PreparedById, preparation.PreparedAt },
            after: new { InvoiceNumber = number, preparation.PreparedById, preparation.PreparedAt },
            metadata: new { Reason = reason.Trim(), SupplierInvoiceId = invoice.Id }, correlationId: correlation);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
