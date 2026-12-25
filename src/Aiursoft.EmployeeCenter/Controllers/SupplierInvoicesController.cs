using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ProcurementViewModels;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class SupplierInvoicesController(EmployeeCenterDbContext db, UserManager<User> users,
    SupplierInvoiceService invoiceService, StorageService storage, AttachmentService attachments,
    IAuthorizationService authorization, ApprovalCountService approvalCounts, SupplierInvoiceExtractionService extraction) : Controller
{
    [HttpGet]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3,
        CascadedLinksGroupName = "Finance", CascadedLinksIcon = "dollar-sign", CascadedLinksOrder = 6,
        LinkText = "Supplier Invoices", LinkOrder = 5)]
    public async Task<IActionResult> Index(Guid? orderId, Guid? attachmentId)
    {
        var user = await users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canReview = (await authorization.AuthorizeAsync(User, AppPermissionNames.CanRegisterSupplierInvoices)).Succeeded;
        var canFollowUp = (await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded;
        if (!canReview && !canFollowUp) return Forbid();
        if (!orderId.HasValue)
        {
            var orders = await approvalCounts.GetSupplierInvoiceRegistrationOrders(user.Id)
                .Include(order => order.Supplier).OrderBy(order => order.OrderNo).ToListAsync();
            var orderIds = orders.Select(order => order.Id).ToArray();
            var amounts = await db.SupplierInvoices.AsNoTracking()
                .Where(invoice => orderIds.Contains(invoice.PurchaseOrderId))
                .GroupBy(invoice => invoice.PurchaseOrderId)
                .Select(group => new { OrderId = group.Key, Amount = group.Sum(invoice => invoice.GrossAmount) })
                .ToListAsync();
            return this.StackView(new SupplierInvoiceInboxViewModel
            {
                Orders = orders,
                RegisteredAmounts = amounts.ToDictionary(item => item.OrderId, item => item.Amount)
            }, "Inbox");
        }
        var order = await db.PurchaseOrders.AsNoTracking().Include(o => o.Supplier)
            .SingleOrDefaultAsync(o => o.Id == orderId.Value);
        if (order == null) return NotFound();
        var canRegister = canReview && order.RequestedById != user.Id &&
            order.BusinessStatus is PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted;
        var uploadedId = TempData.Peek($"SupplierInvoiceAttachmentId:{orderId.Value}:{user.Id}") as string;
        var linkedEvidence = await db.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
            .Where(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.OwnerId.ToLower() == orderId.Value.ToString() &&
                link.Category == AttachmentCategory.Invoice && link.RemovedAt == null).ToListAsync();
        var registeredIds = await db.SupplierInvoices.AsNoTracking().Where(i => i.PurchaseOrderId == orderId.Value)
            .Select(i => i.AttachmentId).ToListAsync();
        var linkedUploads = linkedEvidence.Select(link => link.Attachment).OfType<Attachment>()
            .Where(item => !registeredIds.Contains(item.Id))
            .DistinctBy(item => item.Id).ToList();
        var choices = linkedUploads.GroupBy(item => item.Sha256, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).First()).ToList();
        var duplicateUploads = linkedUploads.Except(choices).ToList();
        var selectedId = attachmentId.HasValue && choices.Any(item => item.Id == attachmentId.Value) ? attachmentId :
            Guid.TryParse(uploadedId, out var stagedId) && choices.Any(item => item.Id == stagedId) ? stagedId :
            choices.Count == 1 ? choices[0].Id : (Guid?)null;
        var correctable = new HashSet<Guid>();
        if (canRegister)
        {
            foreach (var registered in await db.SupplierInvoices.AsNoTracking().Where(i => i.PurchaseOrderId == order.Id).ToListAsync())
            {
                try
                {
                    await invoiceService.RequireNumberCorrectionEligibleAsync(registered, user);
                    correctable.Add(registered.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException or ArgumentException) { }
            }
        }
        return this.StackView(new SupplierInvoiceViewModel
        {
            PurchaseOrderId = orderId.Value, Order = order, CanRegister = canRegister, CorrectableInvoiceIds = correctable,
            DuplicateUploads = duplicateUploads,
            UploadedEvidence = choices, SelectedAttachmentId = selectedId,
            Preparations = await db.SupplierInvoicePreparations.AsNoTracking()
                .Where(item => item.PurchaseOrderId == orderId.Value).ToListAsync(),
            UnlinkedUploads = canReview ? (await db.Attachments.AsNoTracking()
                .Where(item => item.UploadedById == user.Id && item.DeletedAt == null &&
                    item.StorageArea == AttachmentStorageArea.Vault && item.Size > 0 &&
                    !db.SupplierInvoices.Any(invoice => invoice.AttachmentId == item.Id) &&
                    !db.InvoiceDocuments.Any(document => document.PrimaryAttachmentId == item.Id) &&
                    !db.AttachmentLinks.Any(link => link.AttachmentId == item.Id && link.RemovedAt == null))
                .OrderBy(item => item.CreatedAt).Take(100).ToListAsync())
                .GroupBy(item => item.Sha256, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).First())
                .ToList() : [],
            CanSubmitEvidence = canReview || canFollowUp,
            Evidence = linkedEvidence,
            UploadUrl = canReview || canFollowUp ? storage.GetProcurementEvidenceUploadUrl($"business-attachments/{user.Id}",
                maxSizeInMb: 20, subjectUserId: user.Id) : null,
            Invoices = await db.SupplierInvoices.AsNoTracking().Include(i => i.Attachment)
                .Where(i => i.PurchaseOrderId == orderId.Value).OrderByDescending(i => i.RegisteredAt).ToListAsync()
        });
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanRegisterSupplierInvoices)]
    public async Task<IActionResult> CorrectNumber(Guid invoiceId)
    {
        var actor = await users.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        var invoice = await db.SupplierInvoices.AsNoTracking().Include(i => i.PurchaseOrder).SingleOrDefaultAsync(i => i.Id == invoiceId);
        if (invoice == null) return NotFound();
        try { await invoiceService.RequireNumberCorrectionEligibleAsync(invoice, actor); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
        {
            TempData["SupplierInvoiceError"] = ex.Message;
            return RedirectToAction(nameof(Index), new { orderId = invoice.PurchaseOrderId });
        }
        return this.StackView(new CorrectSupplierInvoiceNumberViewModel
        {
            InvoiceId = invoice.Id, Invoice = invoice, OriginalNumber = invoice.InvoiceNumber,
            OrderVersion = invoice.PurchaseOrder!.Version
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanRegisterSupplierInvoices)]
    public async Task<IActionResult> CorrectNumber(CorrectSupplierInvoiceNumberViewModel model)
    {
        var actor = await users.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        var invoice = await db.SupplierInvoices.AsNoTracking().Include(i => i.PurchaseOrder).SingleOrDefaultAsync(i => i.Id == model.InvoiceId);
        if (invoice == null) return NotFound();
        try
        {
            if (!ModelState.IsValid) throw new InvalidOperationException("输入格式无效，请检查号码、原因及复核确认。");
            await invoiceService.CorrectNumberAsync(model.InvoiceId, model.OrderVersion, model.OriginalNumber,
                model.NewNumber, model.Reason, model.ReviewedOriginal, actor);
            TempData["SupplierInvoiceNotice"] = "发票号码已更正并留存审计；金额、日期、原件及 UAT 标识未变更，不会自动发起付款。";
            return RedirectToAction(nameof(Index), new { orderId = invoice.PurchaseOrderId });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or IOException or ArgumentException)
        {
            ModelState.AddModelError(string.Empty, ex is DbUpdateException
                ? "记录已变更或发生重复，请返回订单刷新后重试。" : ex.Message);
            model.Invoice = invoice;
            return this.StackView(model);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkUnassignedEvidence(Guid orderId, Guid attachmentId)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanRegisterSupplierInvoices)).Succeeded) return Forbid();
        var user = await users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(item => item.Id == orderId);
        if (order == null || order.RequestedById == user.Id ||
            order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or
                PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted)) return Forbid();
        var attachment = await db.Attachments.SingleOrDefaultAsync(item => item.Id == attachmentId &&
            item.UploadedById == user.Id && item.StorageArea == AttachmentStorageArea.Vault &&
            item.DeletedAt == null && item.Size > 0);
        if (attachment == null || !ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName) ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected ||
            await db.AttachmentLinks.AnyAsync(link => link.AttachmentId == attachmentId && link.RemovedAt == null) ||
            await db.SupplierInvoices.AnyAsync(invoice => invoice.AttachmentId == attachmentId) ||
            await db.InvoiceDocuments.AnyAsync(document => document.PrimaryAttachmentId == attachmentId)) return BadRequest("This upload is no longer available for linkage.");
        try
        {
            var path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
            if (!System.IO.File.Exists(path) || new FileInfo(path).Length != attachment.Size)
                throw new InvalidOperationException("Uploaded evidence is missing or has changed.");
            await using var stream = System.IO.File.OpenRead(path);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
            if (!string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Uploaded evidence no longer matches its registered digest.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            TempData["SupplierInvoiceError"] = ex.Message;
            return RedirectToAction(nameof(Index), new { orderId });
        }
        var canonical = await db.Attachments.AsNoTracking()
            .Where(item => item.UploadedById == user.Id && item.StorageArea == AttachmentStorageArea.Vault &&
                item.DeletedAt == null && item.Sha256 == attachment.Sha256 &&
                !db.AttachmentLinks.Any(link => link.AttachmentId == item.Id && link.RemovedAt == null) &&
                !db.SupplierInvoices.Any(invoice => invoice.AttachmentId == item.Id) &&
                !db.InvoiceDocuments.Any(document => document.PrimaryAttachmentId == item.Id))
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).Select(item => item.Id).FirstAsync();
        if (canonical != attachment.Id) return BadRequest("Select the first uploaded copy of this file; duplicate uploads are retained for audit only.");
        db.AttachmentLinks.Add(new AttachmentLink
        {
            AttachmentId = attachmentId, OwnerType = AttachmentOwnerType.PurchaseOrder,
            OwnerId = orderId.ToString(), Category = AttachmentCategory.Invoice,
            CreatedById = user.Id, CreatedByDisplayName = user.DisplayName
        });
        await db.SaveChangesAsync();
        await TryExtractAsync(orderId, attachmentId, user);
        TempData[$"SupplierInvoiceAttachmentId:{orderId}:{user.Id}"] = attachmentId.ToString();
        TempData["SupplierInvoiceNotice"] = $"Linked {attachment.OriginalFileName} to this purchase order; invoice registration is still pending.";
        return RedirectToAction(nameof(Index), new { orderId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegisterFile(Guid orderId, string storagePath)
    {
        var canReview = (await authorization.AuthorizeAsync(User, AppPermissionNames.CanRegisterSupplierInvoices)).Succeeded;
        var canFollowUp = (await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded;
        if (!canReview && !canFollowUp) return Forbid();
        var user = await users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!await db.PurchaseOrders.AsNoTracking().AnyAsync(o => o.Id == orderId &&
            (o.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
             o.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
             o.BusinessStatus == PurchaseOrderBusinessStatus.Accepted))) return NotFound();
        if (string.IsNullOrWhiteSpace(storagePath) ||
            !ProcurementEvidenceFilePolicy.IsAllowedFileName(Path.GetFileName(storagePath.Replace('\\', '/'))))
            return BadRequest("Upload a PDF, JPG, JPEG or PNG invoice file.");
        try
        {
            var fullPath = storage.GetFilePhysicalPath(storagePath, isVault: true);
            if (!System.IO.File.Exists(fullPath)) return BadRequest("Uploaded file is unavailable.");
            await using var stream = System.IO.File.OpenRead(fullPath);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream)).ToLowerInvariant();
            var existing = await db.Attachments.AsNoTracking()
                .Where(item => item.UploadedById == user.Id && item.StorageArea == AttachmentStorageArea.Vault &&
                    item.DeletedAt == null && item.Sha256 == hash && item.Size == stream.Length &&
                    item.Links.Any(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                        link.OwnerId.ToLower() == orderId.ToString() && link.Category == AttachmentCategory.Invoice &&
                        link.RemovedAt == null))
                .OrderBy(item => item.CreatedAt).FirstOrDefaultAsync();
            if (existing != null)
            {
                await TryExtractAsync(orderId, existing.Id, user);
                TempData[$"SupplierInvoiceAttachmentId:{orderId}:{user.Id}"] = existing.Id.ToString();
                TempData["SupplierInvoiceNotice"] = $"{existing.OriginalFileName} is already linked to this order; the original is selected. No duplicate entry was created.";
                return RedirectToAction(nameof(Index), new { orderId });
            }
            var attachment = await attachments.RegisterExistingAsync(storagePath, AttachmentStorageArea.Vault,
                Path.GetFileName(storagePath.Replace('\\', '/')), null, user);
            db.AttachmentLinks.Add(new AttachmentLink
            {
                AttachmentId = attachment.Id, OwnerType = AttachmentOwnerType.PurchaseOrder,
                OwnerId = orderId.ToString(), Category = AttachmentCategory.Invoice,
                CreatedById = user.Id, CreatedByDisplayName = user.DisplayName
            });
            await db.SaveChangesAsync();
            await TryExtractAsync(orderId, attachment.Id, user);
            if (canReview) TempData[$"SupplierInvoiceAttachmentId:{orderId}:{user.Id}"] = attachment.Id.ToString();
            TempData["SupplierInvoiceNotice"] = $"Uploaded {attachment.OriginalFileName} and linked it to this purchase order. Review the original before registration.";
            return RedirectToAction(nameof(Index), new { orderId });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or FileNotFoundException)
        { return BadRequest(ex.Message); }
    }

    private async Task TryExtractAsync(Guid orderId, Guid attachmentId, User user)
    {
        try { await extraction.ExtractLinkedAsync(orderId, attachmentId, user); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { TempData["SupplierInvoiceExtractionNotice"] = "Invoice linked, but extraction could not be recorded. Use repair on the preparation page."; }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(ConfirmSupplierInvoiceViewModel model)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanRegisterSupplierInvoices)).Succeeded) return Forbid();
        var user = await users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!ModelState.IsValid)
        {
            TempData["SupplierInvoiceError"] = string.Join(" ", ModelState
                .SelectMany(entry => entry.Value?.Errors.Select(error =>
                    $"{entry.Key}: {error.ErrorMessage}") ?? []).Where(message => !string.IsNullOrWhiteSpace(message)));
            return RedirectToAction(nameof(Index), new { orderId = model.PurchaseOrderId, attachmentId = model.AttachmentId });
        }
        try
        {
            var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == model.PurchaseOrderId);
            if (order == null) return NotFound();
            var preparation = await db.SupplierInvoicePreparations.AsNoTracking()
                .SingleOrDefaultAsync(item => item.PurchaseOrderId == order.Id && item.AttachmentId == model.AttachmentId);
            if (preparation == null)
                throw new InvalidOperationException("Procurement must prepare this invoice's number, issue date and amount before AP confirmation.");
            await invoiceService.RegisterAsync(order.Id, order.SupplierId, preparation.InvoiceNumber,
                preparation.IssueDate, preparation.GrossAmount, preparation.AttachmentId,
                "AP reviewed original invoice and confirmed procurement-prepared facts for this order.", user, model.ConfirmReviewed);
            return RedirectToAction(nameof(Index), new { orderId = model.PurchaseOrderId });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or DbUpdateException)
        {
            TempData["SupplierInvoiceError"] = ex is DbUpdateException
                ? "Supplier invoice was registered concurrently or has duplicate evidence." : ex.Message;
            return RedirectToAction(nameof(Index), new { orderId = model.PurchaseOrderId, attachmentId = model.AttachmentId });
        }
    }

    [HttpGet]
    public async Task<IActionResult> ReviewEvidence(Guid orderId, Guid attachmentId)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanRegisterSupplierInvoices)).Succeeded) return Forbid();
        var user = await users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId);
        if (attachment == null || attachment.StorageArea != AttachmentStorageArea.Vault || attachment.DeletedAt != null ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected ||
            !await db.PurchaseOrders.AsNoTracking().AnyAsync(o => o.Id == orderId && o.RequestedById != user.Id) ||
            !await db.AttachmentLinks.AsNoTracking().AnyAsync(l =>
                l.AttachmentId == attachmentId && l.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                l.OwnerId.ToLower() == orderId.ToString() && l.Category == AttachmentCategory.Invoice && l.RemovedAt == null)) return NotFound();
        string path;
        try { path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true); }
        catch (ArgumentException) { return NotFound(); }
        if (!System.IO.File.Exists(path)) return NotFound();
        var contentType = Path.GetExtension(attachment.OriginalFileName).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", _ => null
        };
        if (contentType == null) return NotFound();
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.XContentTypeOptions = "nosniff";
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }

    [HttpGet]
    public async Task<IActionResult> Evidence(Guid invoiceId)
    {
        if (!(await authorization.AuthorizeAsync(User, AppPermissionNames.CanRegisterSupplierInvoices)).Succeeded &&
            !(await authorization.AuthorizeAsync(User, AppPermissionNames.CanExecuteProcurement)).Succeeded) return Forbid();
        var invoice = await db.SupplierInvoices.AsNoTracking().Include(i => i.Attachment)
            .SingleOrDefaultAsync(i => i.Id == invoiceId);
        if (invoice?.Attachment == null || invoice.Attachment.DeletedAt != null ||
            invoice.Attachment.StorageArea != AttachmentStorageArea.Vault ||
            !await db.AttachmentLinks.AsNoTracking().AnyAsync(link => link.AttachmentId == invoice.AttachmentId &&
                link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.OwnerId.ToLower() == invoice.PurchaseOrderId.ToString() &&
                link.Category == AttachmentCategory.Invoice && link.RemovedAt == null)) return NotFound();
        string path;
        try { path = storage.GetFilePhysicalPath(invoice.Attachment.StoragePath, isVault: true); }
        catch (ArgumentException) { return NotFound(); }
        if (!System.IO.File.Exists(path)) return NotFound();
        var contentType = Path.GetExtension(invoice.Attachment.OriginalFileName).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream"
        };
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.XContentTypeOptions = "nosniff";
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }
}
