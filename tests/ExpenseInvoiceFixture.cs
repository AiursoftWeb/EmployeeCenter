using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Tests;

internal static class ExpenseInvoiceFixture
{
    public static async Task AddConfirmedAsync(EmployeeCenterDbContext db, Guid claimId)
    {
        var claim = await db.ExpenseClaims.SingleAsync(value => value.Id == claimId);
        var items = await db.ExpenseItems.Where(item => item.ExpenseClaimId == claimId && !item.IsDeleted).ToListAsync();
        foreach (var item in items)
        {
            var hash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            var attachment = new Attachment
            {
                StoragePath = $"test-invoices/{hash}.pdf", OriginalFileName = "invoice.pdf", Sha256 = hash,
                ScanStatus = AttachmentScanStatus.Clean, UploadedById = claim.SubmitterId
            };
            attachment.Links.Add(new AttachmentLink
            {
                OwnerType = AttachmentOwnerType.ExpenseClaim, OwnerId = claim.Id.ToString(),
                Category = AttachmentCategory.Invoice, CreatedById = claim.SubmitterId
            });
            var document = new InvoiceDocument
            {
                ExpenseClaimId = claimId, ExpenseItemId = item.Id, PrimaryAttachment = attachment, FileSha256 = hash, ConfirmedFileSha256 = hash,
                IdentityFingerprint = InvoiceDocumentService.ComputeIdentityFingerprint(null, hash, "TEST-SELLER"),
                DocumentType = InvoiceDocumentType.Electronic, InvoiceNumber = hash, SellerTaxIdentifier = "TEST-SELLER",
                IssueDate = DateTime.UtcNow.Date, Currency = claim.ClaimCurrency, GrossAmount = item.ReimbursableAmount,
                DocumentFormat = InvoiceDocumentFormat.Pdf,
                VerificationStatus = InvoiceVerificationStatus.MachineConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear,
                ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed, ConfirmedAt = DateTime.UtcNow
            };
            db.InvoiceDocuments.Add(document);
        }
        await db.SaveChangesAsync();
    }
}
