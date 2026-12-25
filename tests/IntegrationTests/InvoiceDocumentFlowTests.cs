using System.Net.Http.Json;
using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.FileStorage;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class InvoiceDocumentFlowTests : TestBase
{
    [TestMethod]
    public async Task ExpenseInvoiceUploadAutomaticallyCreatesOneProcessingJob()
    {
        await LoginAsAdmin();
        Guid claimId;
        string adminId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Upload Invoice Company", EntityCode = $"UIC-{Guid.NewGuid():N}" };
            var claim = Claim(admin, company, "EXP-UPLOAD-INVOICE", "Uploaded invoice claim");
            var item = Item(claim, "Uploaded invoice item", 100m);
            db.AddRange(claim, item);
            await db.SaveChangesAsync();
            claimId = claim.Id;
            adminId = admin.Id;
        }
        var storage = GetService<Aiursoft.EmployeeCenter.Services.FileStorage.StorageService>();
        var logicalPath = $"business-attachments/{adminId}/{Guid.NewGuid():N}.pdf";
        await using (var stream = new MemoryStream("%PDF-1.4 invoice"u8.ToArray()))
        {
            await storage.SaveFromStream(logicalPath, stream, isVault: true);
        }

        long itemId;
        using (var scope = Server.Services.CreateScope())
            itemId = await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseItems
                .Where(item => item.ExpenseClaimId == claimId).Select(item => item.Id).SingleAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/ExpenseClaims/RegisterEvidence/{claimId}")
        {
            Content = JsonContent.Create(new { expenseItemId = itemId, storagePath = logicalPath, originalFileName = "invoice-http.pdf", category = AttachmentCategory.Invoice })
        };
        request.Headers.Add("RequestVerificationToken", await GetAntiCsrfToken($"/ExpenseClaims/Details/{claimId}"));
        using var upload = await Http.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, upload.StatusCode, await upload.Content.ReadAsStringAsync());

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var document = await verifyDb.InvoiceDocuments.Include(item => item.ProcessingJob)
            .SingleAsync(item => item.ExpenseClaimId == claimId);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.Queued, document.ProcessingStatus);
        Assert.AreEqual(DocumentProcessingJobStatus.Pending, document.ProcessingJob?.Status);
        Assert.AreEqual(1, await verifyDb.AttachmentLinks.CountAsync(link =>
            link.OwnerType == AttachmentOwnerType.ExpenseClaim && link.OwnerId == claimId.ToString() && link.Category == AttachmentCategory.Invoice));
    }

    [TestMethod]
    public async Task ManualConfirmationAndAllocationEndpointsAreGone()
    {
        await LoginAsAdmin();
        var tokenUrl = "/ExpenseClaims/Create";
        var confirm = await PostForm("/InvoiceDocuments/Confirm", new Dictionary<string, string>
        {
            ["Id"] = Guid.NewGuid().ToString(), ["Version"] = "0", ["DocumentType"] = "Electronic",
            ["InvoiceNumber"] = "FORGED", ["SellerTaxIdentifier"] = "FORGED", ["IssueDate"] = "2026-08-01", ["GrossAmount"] = "1", ["Currency"] = "CNY"
        }, tokenUrl);
        var allocate = await PostForm("/InvoiceDocuments/Allocate", new Dictionary<string, string>
        {
            ["Id"] = Guid.NewGuid().ToString(), ["ExpenseItemId"] = "1", ["Amount"] = "1"
        }, tokenUrl);

        Assert.AreEqual(HttpStatusCode.Gone, confirm.StatusCode);
        Assert.AreEqual(HttpStatusCode.Gone, allocate.StatusCode);
    }

    [TestMethod]
    public async Task UnrelatedSubmitterCannotReadOrMutateInvoiceDocument()
    {
        Guid documentId;
        long version;
        Guid claimId;
        Guid attachmentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Private Invoice Company", EntityCode = $"PIC-{Guid.NewGuid():N}" };
            var claim = Claim(admin, company, "EXP-PRIVATE-INVOICE", "Private invoice claim");
            var attachment = AttachmentFor(claim, admin, "private.pdf", new string('2', 64));
            var document = DocumentFor(claim, attachment);
            db.AddRange(claim, attachment, document);
            await db.SaveChangesAsync();
            documentId = document.Id;
            version = document.Version;
            claimId = claim.Id;
            attachmentId = attachment.Id;
        }
        var outsiderEmail = $"invoice-outsider-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        using (var scope = Server.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var outsider = new User { UserName = outsiderEmail.Split('@')[0], Email = outsiderEmail, DisplayName = "Invoice Outsider", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await userManager.CreateAsync(outsider, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = outsider.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanSubmitReimbursement });
            await db.SaveChangesAsync();
        }
        await LoginAsAsync(outsiderEmail, password);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/InvoiceDocuments/Details/{documentId}")).StatusCode);
        var queue = await PostForm("/InvoiceDocuments/Queue", new Dictionary<string, string>
        {
            ["claimId"] = claimId.ToString(),
            ["attachmentId"] = attachmentId.ToString()
        });
        Assert.AreEqual(HttpStatusCode.Gone, queue.StatusCode);
        var confirm = await PostForm("/InvoiceDocuments/Confirm", new Dictionary<string, string>
        {
            ["Id"] = documentId.ToString(), ["Version"] = version.ToString(),
            ["DocumentType"] = InvoiceDocumentType.Electronic.ToString(), ["InvoiceNumber"] = "FORGED",
            ["SellerTaxIdentifier"] = "FORGED", ["IssueDate"] = "2026-08-01", ["GrossAmount"] = "1", ["Currency"] = "CNY"
        });
        Assert.AreEqual(HttpStatusCode.Gone, confirm.StatusCode);
    }

    [TestMethod]
    public async Task FinanceApproverCanReadButCannotEditSubmittedInvoice()
    {
        Guid documentId;
        long version;
        var financeEmail = $"invoice-finance-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var finance = new User { UserName = financeEmail.Split('@')[0], Email = financeEmail, DisplayName = "Invoice Finance", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await userManager.CreateAsync(finance, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.AddRange(
                new IdentityUserClaim<string> { UserId = finance.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanApproveReimbursement },
                new IdentityUserClaim<string> { UserId = finance.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanSubmitReimbursement });
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Review Invoice Company", EntityCode = $"RIC-{Guid.NewGuid():N}" };
            var claim = Claim(admin, company, "EXP-REVIEW-INVOICE", "Review invoice claim");
            claim.BusinessStatus = ExpenseClaimBusinessStatus.FinanceReview;
            claim.ApprovalStatus = ExpenseApprovalStatus.Pending;
            var attachment = AttachmentFor(claim, admin, "review.pdf", new string('3', 64));
            var document = DocumentFor(claim, attachment);
            db.AddRange(claim, attachment, document);
            await db.SaveChangesAsync();
            documentId = document.Id;
            version = document.Version;
        }
        await LoginAsAsync(financeEmail, password);
        var library = await Http.GetStringAsync("/InvoiceDocuments/Index");
        Assert.IsFalse(library.Contains("review.pdf", StringComparison.Ordinal));
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync($"/InvoiceDocuments/Details/{documentId}")).StatusCode);
        var confirm = await PostForm("/InvoiceDocuments/Confirm", new Dictionary<string, string>
        {
            ["Id"] = documentId.ToString(), ["Version"] = version.ToString(),
            ["DocumentType"] = InvoiceDocumentType.Electronic.ToString(), ["InvoiceNumber"] = "REVIEW",
            ["SellerTaxIdentifier"] = "REVIEW", ["IssueDate"] = "2026-08-01", ["GrossAmount"] = "1", ["Currency"] = "CNY"
        }, tokenUrl: "/ExpenseClaims/Create");
        Assert.AreEqual(HttpStatusCode.Gone, confirm.StatusCode);
    }

    private static ExpenseClaim Claim(User owner, CompanyEntity company, string number, string title) => new()
    {
        ClaimNo = number,
        SubmitterId = owner.Id,
        SubmitterDisplayName = owner.DisplayName,
        CompanyEntity = company,
        Title = title,
        ClaimCurrency = "CNY"
    };

    private static ExpenseItem Item(ExpenseClaim claim, string description, decimal amount) => new()
    {
        ExpenseClaim = claim,
        Sequence = 1,
        ExpenseDate = DateTime.UtcNow.Date,
        CategoryCode = "Other",
        Description = description,
        OriginalAmount = amount,
        OriginalCurrency = "CNY",
        ReimbursableAmount = amount
    };

    private static Attachment AttachmentFor(ExpenseClaim claim, User owner, string fileName, string hash, string? storagePath = null)
    {
        var attachment = new Attachment
        {
            StoragePath = storagePath ?? $"business-attachments/{owner.Id}/{Guid.NewGuid():N}-{fileName}",
            OriginalFileName = fileName,
            ContentType = "application/pdf",
            Sha256 = hash,
            UploadedById = owner.Id,
            UploadedByDisplayName = owner.DisplayName
        };
        attachment.Links.Add(new AttachmentLink
        {
            OwnerType = AttachmentOwnerType.ExpenseClaim,
            OwnerId = claim.Id.ToString(),
            Category = AttachmentCategory.Invoice,
            CreatedById = owner.Id,
            CreatedByDisplayName = owner.DisplayName
        });
        return attachment;
    }

    private static InvoiceDocument DocumentFor(ExpenseClaim claim, Attachment attachment)
    {
        var document = new InvoiceDocument
        {
            ExpenseClaim = claim,
            PrimaryAttachment = attachment,
            FileSha256 = attachment.Sha256,
            Currency = claim.ClaimCurrency
        };
        document.ProcessingJob = new DocumentProcessingJob { ProcessorVersion = "invoice-ocr-v1" };
        return document;
    }
}
