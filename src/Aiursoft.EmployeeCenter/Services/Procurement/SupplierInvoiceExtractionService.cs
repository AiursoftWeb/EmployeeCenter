using System.Security.Cryptography;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public class SupplierInvoiceExtractionService(EmployeeCenterDbContext db, StorageService storage, AuditService audit) : IScopedDependency
{
    public async Task<SupplierInvoiceExtraction?> ExtractLinkedAsync(Guid orderId, Guid attachmentId, User actor,
        CancellationToken cancellationToken = default)
    {
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId, cancellationToken);
        if (attachment == null || attachment.DeletedAt != null || attachment.StorageArea != AttachmentStorageArea.Vault ||
            attachment.ScanStatus == AttachmentScanStatus.Rejected || attachment.Size <= 0 ||
            !ProcurementEvidenceFilePolicy.IsAllowedFileName(attachment.OriginalFileName)) return null;
        var links = await db.AttachmentLinks.AsNoTracking().Where(l => l.AttachmentId == attachmentId && l.RemovedAt == null)
            .ToListAsync(cancellationToken);
        if (links.Count != 1 || links[0].OwnerType != AttachmentOwnerType.PurchaseOrder ||
            !Guid.TryParse(links[0].OwnerId, out var ownerId) || ownerId != orderId ||
            links[0].Category != AttachmentCategory.Invoice ||
            !await db.PurchaseOrders.AnyAsync(o => o.Id == orderId, cancellationToken)) return null;
        var existing = await db.SupplierInvoiceExtractions.SingleOrDefaultAsync(e =>
            e.PurchaseOrderId == orderId && e.AttachmentId == attachmentId, cancellationToken);
        if (existing != null && string.Equals(existing.SourceSha256, attachment.Sha256, StringComparison.OrdinalIgnoreCase)) return existing;
        var started = DateTime.UtcNow;
        var result = existing ?? new SupplierInvoiceExtraction
        {
            PurchaseOrderId = orderId, AttachmentId = attachmentId, SourceSha256 = attachment.Sha256,
            TriggeredById = actor.Id
        };
        result.SourceSha256 = attachment.Sha256;
        result.Attempts++;
        result.StartedAt = started;
        result.InvoiceNumber = null;
        result.IssueDate = null;
        result.GrossAmount = null;
        result.Seller = null;
        result.Currency = null;
        result.Error = null;
        try
        {
            var path = storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
            if (!File.Exists(path) || new FileInfo(path).Length != attachment.Size)
                throw new InvalidOperationException("Invoice source file is missing or its size changed.");
            await using (var stream = File.OpenRead(path))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
                if (!hash.Equals(attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Invoice source digest does not match the registered attachment.");
            }
            var extension = Path.GetExtension(attachment.OriginalFileName).ToLowerInvariant();
            if (extension == ".pdf")
            {
                try
                {
                    var fields = await SupplierInvoicePdfExtractor.ExtractAsync(path, cancellationToken);
                    result.InvoiceNumber = fields.InvoiceNumber;
                    result.IssueDate = fields.IssueDate;
                    result.GrossAmount = fields.GrossAmount;
                    result.Seller = fields.Seller;
                    result.Currency = fields.Currency;
                    result.Status = SupplierInvoiceExtractionStatus.Complete;
                }
                catch (InvalidOperationException ex)
                {
                    if (ex.Message != SupplierInvoicePdfExtractor.UnavailableMessage)
                    {
                        var text = await SupplierInvoicePdfExtractor.ExtractTextAsync(path, cancellationToken);
                        if (string.IsNullOrWhiteSpace(text)) text = await RunPdfOcrAsync(path, cancellationToken);
                        ReadCandidateText(result, text);
                    }
                    else
                    {
                        var text = await RunPdfOcrAsync(path, cancellationToken);
                        ReadCandidateText(result, text);
                    }
                    result.Error ??= ex.Message;
                }
            }
            else
            {
                ReadCandidateText(result, await RunLocalOcrAsync(path, cancellationToken));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            result.Status = SupplierInvoiceExtractionStatus.Failed;
            result.Error = ex.Message[..Math.Min(1000, ex.Message.Length)];
        }
        result.CompletedAt = DateTime.UtcNow;
        if (existing == null) db.SupplierInvoiceExtractions.Add(result);
        audit.Append("SupplierInvoiceExtraction", result.Id.ToString(), existing == null ? "Extracted" : "ReExtracted", actor,
            after: new { result.PurchaseOrderId, result.AttachmentId, result.SourceSha256, result.Status,
                result.Attempts, result.Error, result.StartedAt, result.CompletedAt });
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    public async Task<int> RepairOrderAsync(Guid orderId, User actor, CancellationToken cancellationToken = default)
    {
        var owner = orderId.ToString();
        var links = await db.AttachmentLinks.AsNoTracking().Where(l => l.OwnerType == AttachmentOwnerType.PurchaseOrder &&
            l.Category == AttachmentCategory.Invoice && l.RemovedAt == null &&
            l.OwnerId.ToLower() == owner)
            .Select(l => new { l.AttachmentId, l.OwnerId }).ToListAsync(cancellationToken);
        var count = 0;
        foreach (var link in links.Where(l => Guid.TryParse(l.OwnerId, out var id) && id == orderId)
                     .DistinctBy(l => l.AttachmentId).Take(100))
        {
            var existing = await db.SupplierInvoiceExtractions.AsNoTracking().AnyAsync(e =>
                e.PurchaseOrderId == orderId && e.AttachmentId == link.AttachmentId, cancellationToken);
            if (existing) continue;
            if (await ExtractLinkedAsync(orderId, link.AttachmentId, actor, cancellationToken) != null) count++;
        }
        return count;
    }

    internal static void ReadCandidateText(SupplierInvoiceExtraction result, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            result.Status = SupplierInvoiceExtractionStatus.NeedsOcr;
            result.Error = "No readable invoice text; local OCR may be unavailable or unable to read this file.";
            return;
        }
        var candidates = InvoiceCandidateParser.Parse(Guid.Empty, text, 1m);
        result.InvoiceNumber = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.InvoiceNumber)?.RawValue?.Trim().ToUpperInvariant();
        result.IssueDate = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.IssueDate)?.DateValue;
        result.GrossAmount = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.GrossAmount)?.DecimalValue;
        result.Currency = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.Currency)?.NormalizedValue;
        var seller = Regex.Match(text, @"(?im)^[^\S\r\n]*(?:seller(?:[ \t]+(?:name|legal[ \t]+name))?|vendor(?:[ \t]+name)?|supplier(?:[ \t]+name)?|销售方(?:信息)?[ \t]*(?:名称)?|销方名称)[ \t]*[:：][ \t]*([^\r\n:：]{2,200})[ \t]*$");
        result.Seller = seller.Success ? seller.Groups[1].Value.Trim() : null;
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(result.InvoiceNumber)) missing.Add("invoice number");
        if (result.IssueDate == null) missing.Add("issue date");
        if (result.GrossAmount is null or <= 0) missing.Add("gross amount");
        if (string.IsNullOrWhiteSpace(result.Seller)) missing.Add("seller");
        if (string.IsNullOrWhiteSpace(result.Currency)) missing.Add("currency");
        result.Status = SupplierInvoiceExtractionStatus.NeedsReview;
        result.Error = "Unverified partial invoice candidates; missing or ambiguous: " + (missing.Count == 0 ? "invoice layout (review original)" : string.Join(", ", missing)) + ".";
    }

    private static async Task<string> RunPdfOcrAsync(string path, CancellationToken token)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo("pdftoppm")
        {
            ArgumentList = { "-f", "1", "-l", "1", "-scale-to", "1800", "-png", "-singlefile", path },
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        } };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { return string.Empty; }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var image = new MemoryStream();
        try
        {
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            var buffer = new byte[8192];
            int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (image.Length + count > 12 * 1024 * 1024) return string.Empty;
                image.Write(buffer, 0, count);
            }
            await process.WaitForExitAsync(timeout.Token);
            await stderr;
            if (process.ExitCode != 0 || image.Length == 0) return string.Empty;
            return await RunLocalOcrAsync(null, token, image.ToArray());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return string.Empty; }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    private static async Task<string> RunLocalOcrAsync(string? path, CancellationToken token, byte[]? input = null)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo("tesseract")
        {
            ArgumentList = { path ?? "stdin", "stdout" }, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = input != null, UseShellExecute = false, CreateNoWindow = true
        } };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { return string.Empty; }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            if (input != null)
            {
                await process.StandardInput.BaseStream.WriteAsync(input, timeout.Token);
                process.StandardInput.Close();
            }
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var text = await output;
            await error;
            return process.ExitCode == 0 && text.Length <= 256 * 1024 ? text : string.Empty;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return string.Empty; }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
