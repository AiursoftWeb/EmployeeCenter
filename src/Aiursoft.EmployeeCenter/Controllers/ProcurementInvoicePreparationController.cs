using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ProcurementViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class ProcurementInvoicePreparationController(EmployeeCenterDbContext db, UserManager<User> users,
    IAuthorizationService authorization, ProcurementInvoicePreparationService service, StorageService storage,
    SupplierInvoiceExtractionService extraction, AttachmentService attachments, ApprovalCountService approvalCounts,
    AuditService audit, OutboxService outbox) : Controller
{
    [HttpGet]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3,
        CascadedLinksGroupName = "Finance", CascadedLinksIcon = "dollar-sign", CascadedLinksOrder = 6,
        LinkText = "Prepare supplier invoices", LinkOrder = 4)]
    public async Task<IActionResult> Index(Guid? orderId)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded) return Forbid();
        if (orderId == null)
        {
            var orders = await approvalCounts.GetProcurementInvoiceFollowUpOrders()
                .Include(o => o.Supplier).OrderByDescending(o => o.CreationTime).Take(100).ToListAsync();
            return this.StackView(new ProcurementInvoicePreparationViewModel { Order = null, AvailableOrders = orders });
        }
        var order = await db.PurchaseOrders.AsNoTracking().Include(o => o.Supplier).SingleOrDefaultAsync(o => o.Id == orderId);
        if (order == null) return NotFound();
        if (order.Currency != "CNY" || order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or
            PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted)) return Forbid();
        var actor = await users.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        var preparations = await db.SupplierInvoicePreparations.AsNoTracking().Include(p => p.Attachment)
            .Where(p => p.PurchaseOrderId == order.Id).OrderBy(p => p.PreparedAt).ToListAsync();
        var confirmed = await db.SupplierInvoices.AsNoTracking().Where(i => i.PurchaseOrderId == order.Id).ToListAsync();
        var used = preparations.Select(p => p.AttachmentId).Concat(confirmed.Select(i => i.AttachmentId)).ToHashSet();
        var links = await db.AttachmentLinks.AsNoTracking().Include(l => l.Attachment)
            .Where(l => l.OwnerType == AttachmentOwnerType.PurchaseOrder && l.OwnerId.ToLower() == order.Id.ToString() &&
                l.Category == AttachmentCategory.Invoice && l.RemovedAt == null).ToListAsync();
        return this.StackView(new ProcurementInvoicePreparationViewModel
        {
            PurchaseOrderId = order.Id, Order = order, Preparations = preparations, ConfirmedInvoices = confirmed,
            InvoiceUploadUrl = storage.GetProcurementEvidenceUploadUrl($"business-attachments/{actor.Id}",
                maxSizeInMb: 20, subjectUserId: actor.Id),
            Extractions = await db.SupplierInvoiceExtractions.AsNoTracking().Where(e => e.PurchaseOrderId == order.Id).ToListAsync(),
            WithdrawnEvidence = await db.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
                .Where(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                    link.OwnerId.ToLower() == order.Id.ToString() && link.Category == AttachmentCategory.Invoice &&
                    link.RemovedAt != null).Select(link => link.Attachment!).ToListAsync(),
            AvailableEvidence = links.Select(l => l.Attachment).OfType<Attachment>()
                .Where(a => !used.Contains(a.Id) && a.StorageArea == AttachmentStorageArea.Vault &&
                    a.DeletedAt == null && a.ScanStatus != AttachmentScanStatus.Rejected && a.Size > 0 &&
                    ProcurementEvidenceFilePolicy.IsAllowedFileName(a.OriginalFileName))
                .DistinctBy(a => a.Id).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkInvoiceFile(Guid orderId, string storagePath)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded) return Forbid();
        var actor = await users.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        if (!await db.PurchaseOrders.AsNoTracking().AnyAsync(order => order.Id == orderId && order.Currency == "CNY" &&
            (order.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
             order.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
             order.BusinessStatus == PurchaseOrderBusinessStatus.Accepted))) return NotFound();
        if (string.IsNullOrWhiteSpace(storagePath) ||
            !ProcurementEvidenceFilePolicy.IsAllowedFileName(Path.GetFileName(storagePath.Replace('\\', '/'))))
            return BadRequest("Upload a real PDF, JPG, JPEG or PNG invoice file.");
        try
        {
            var file = storage.GetVaultSubfolderFilePhysicalPath(storagePath, $"business-attachments/{actor.Id}");
            if (!System.IO.File.Exists(file) || new FileInfo(file).Length is <= 0 or > 20 * 1024 * 1024)
                return BadRequest("The uploaded invoice is missing or invalid.");
            await using var stream = System.IO.File.OpenRead(file);
            var digest = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream)).ToLowerInvariant();
            var existingLink = await db.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
                .FirstOrDefaultAsync(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                    link.OwnerId.ToLower() == orderId.ToString() && link.Category == AttachmentCategory.Invoice &&
                    link.RemovedAt == null && link.Attachment != null && link.Attachment.Sha256 == digest);
            if (existingLink != null)
            {
                TempData["InvoicePreparationNotice"] = "This original is already linked to this order; no duplicate invoice was added.";
                return RedirectToAction(nameof(Index), new { orderId });
            }
            var attachment = await db.Attachments.SingleOrDefaultAsync(item => item.StorageArea == AttachmentStorageArea.Vault && item.StoragePath == storagePath);
            if (attachment != null && (attachment.UploadedById != actor.Id || attachment.DeletedAt != null ||
                attachment.ScanStatus == AttachmentScanStatus.Rejected || attachment.Size != stream.Length ||
                !string.Equals(attachment.Sha256, digest, StringComparison.OrdinalIgnoreCase)))
                return BadRequest("This file is unavailable or no longer matches the registered original.");
            attachment ??= await attachments.RegisterExistingAsync(storagePath, AttachmentStorageArea.Vault,
                Path.GetFileName(storagePath.Replace('\\', '/')), null, actor);
            if (await db.AttachmentLinks.AnyAsync(link => link.AttachmentId == attachment.Id && link.RemovedAt == null))
                return BadRequest("This file belongs to another business record; upload the correct invoice original.");
            db.AttachmentLinks.Add(new AttachmentLink { AttachmentId = attachment.Id,
                OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = orderId.ToString(),
                Category = AttachmentCategory.Invoice, CreatedById = actor.Id, CreatedByDisplayName = actor.DisplayName });
            await db.SaveChangesAsync();
            try { await extraction.ExtractLinkedAsync(orderId, attachment.Id, actor); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { TempData["InvoicePreparationNotice"] = "Invoice linked, but extraction failed; use the repair action on this page."; }
            TempData["InvoicePreparationNotice"] ??= "Invoice original linked to this purchase order. Review OCR candidates and prepare its genuine invoice facts for independent AP confirmation.";
            return RedirectToAction(nameof(Index), new { orderId });
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException or DbUpdateException)
        { return BadRequest(exception is DbUpdateException ? "Invoice evidence changed concurrently; reload and retry." : exception.Message); }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WithdrawMistakenInvoice(Guid orderId, Guid attachmentId, string reason)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded) return Forbid();
        var actor = await users.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return BadRequest("Provide a reason for withdrawing the mistakenly linked invoice file.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        var link = await db.AttachmentLinks.Include(item => item.Attachment).SingleOrDefaultAsync(item =>
            item.AttachmentId == attachmentId && item.OwnerType == AttachmentOwnerType.PurchaseOrder &&
            item.OwnerId.ToLower() == orderId.ToString() && item.Category == AttachmentCategory.Invoice && item.RemovedAt == null);
        if (link?.Attachment is not { StorageArea: AttachmentStorageArea.Vault, DeletedAt: null } attachment)
            return NotFound();
        if (await db.SupplierInvoicePreparations.AnyAsync(item => item.AttachmentId == attachmentId) ||
            await db.SupplierInvoices.AnyAsync(item => item.AttachmentId == attachmentId))
            return Conflict("Prepared or AP-confirmed invoice evidence cannot be withdrawn through this action.");
        if (!await db.PurchaseOrders.AnyAsync(item => item.Id == orderId && item.Currency == "CNY" &&
            (item.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
             item.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
             item.BusinessStatus == PurchaseOrderBusinessStatus.Accepted))) return NotFound();
        link.RemovedAt = DateTime.UtcNow;
        audit.Append("PurchaseOrder", orderId.ToString(), "MistakenInvoiceEvidenceWithdrawn", actor,
            metadata: new { AttachmentId = attachmentId, LinkId = link.Id, Reason = reason.Trim(),
                OriginalFileName = attachment.OriginalFileName });
        outbox.Enqueue("PurchaseOrderMistakenInvoiceEvidenceWithdrawn", new { OrderId = orderId,
            AttachmentId = attachmentId, LinkId = link.Id, ActorId = actor.Id });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        TempData["InvoicePreparationNotice"] = "Wrong invoice removed from this order; original file and extraction remain in the audit history. Other documents were not changed. Upload the correct invoice original.";
        return RedirectToAction(nameof(Index), new { orderId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Repair(Guid orderId)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded) return Forbid();
        var user = await users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!await db.PurchaseOrders.AnyAsync(o => o.Id == orderId && o.Currency == "CNY" &&
            (o.BusinessStatus == PurchaseOrderBusinessStatus.Approved || o.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
             o.BusinessStatus == PurchaseOrderBusinessStatus.Accepted))) return NotFound();
        try { TempData["InvoicePreparationNotice"] = $"Recorded {await extraction.RepairOrderAsync(orderId, user)} previously missing extraction results. Existing results were not retried."; }
        catch (Exception) { TempData["InvoicePreparationError"] = "Repair could not be completed; linked evidence remains available."; }
        return RedirectToAction(nameof(Index), new { orderId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Prepare(ProcurementInvoicePreparationViewModel model)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded) return Forbid();
        var user = await users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(ModelState);
        try
        {
            await service.PrepareAsync(model.PurchaseOrderId, model.AttachmentId, model.InvoiceNumber,
                model.IssueDate, model.GrossAmount, user, isUatSimulation: model.IsUatSimulation);
            TempData["InvoicePreparationNotice"] = "Invoice details prepared. AP must independently review the original and confirm.";
            return RedirectToAction(nameof(Index), new { orderId = model.PurchaseOrderId });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or DbUpdateException)
        {
            TempData["InvoicePreparationError"] = ex is DbUpdateException
                ? "Invoice number or evidence was concurrently prepared; refresh and retry." : ex.Message;
            return RedirectToAction(nameof(Index), new { orderId = model.PurchaseOrderId });
        }
    }

    [HttpGet]
    public async Task<IActionResult> Evidence(Guid orderId, Guid attachmentId)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded) return Forbid();
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId);
        if (attachment == null || attachment.StorageArea != AttachmentStorageArea.Vault || attachment.DeletedAt != null ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected ||
            !await db.AttachmentLinks.AsNoTracking().AnyAsync(l => l.AttachmentId == attachmentId &&
                l.OwnerType == AttachmentOwnerType.PurchaseOrder && l.OwnerId.ToLower() == orderId.ToString() &&
                l.Category == AttachmentCategory.Invoice && l.RemovedAt == null)) return NotFound();
        string path;
        try { path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true); }
        catch (ArgumentException) { return NotFound(); }
        if (!System.IO.File.Exists(path) || new FileInfo(path).Length != attachment.Size) return NotFound();
        await using (var stream = System.IO.File.OpenRead(path))
        {
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
            if (!string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase)) return NotFound();
        }
        var contentType = Path.GetExtension(attachment.OriginalFileName).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", _ => null
        };
        if (contentType == null) return NotFound();
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.XContentTypeOptions = "nosniff";
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }
}
