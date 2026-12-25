using System.Text.Json;
using Aiursoft.EmployeeCenter.Services.FileStorage;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
[DoNotParallelize]
public class BusinessAttachmentTests : TestBase
{
    [TestMethod]
    public async Task OwnerCanRegisterLinkAndRequestDownloadUrl()
    {
        await LoginAsAdmin();
        string adminId;
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var customer = await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var project = new Project
            {
                Code = "PRJ-2026-6101",
                Name = "Business Attachment API Project",
                Type = ProjectType.Internal,
                CustomerId = customer.Id,
                CreatedById = admin.Id
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            adminId = admin.Id;
            projectId = project.Id;
        }

        var storage = GetService<StorageService>();
        var logicalPath = $"business-attachments/{adminId}/evidence.txt";
        await using (var stream = new MemoryStream("evidence"u8.ToArray()))
        {
            await storage.SaveFromStream(logicalPath, stream, isVault: true);
        }

        var registerResponse = await PostForm("/BusinessAttachments/Register", new Dictionary<string, string>
        {
            ["StoragePath"] = logicalPath,
            ["OriginalFileName"] = "evidence.txt",
            ["ContentType"] = "text/plain"
        });
        registerResponse.EnsureSuccessStatusCode();
        using var registerJson = JsonDocument.Parse(await registerResponse.Content.ReadAsStringAsync());
        var attachmentId = registerJson.RootElement.GetProperty("Id").GetGuid();

        var linkResponse = await PostForm($"/BusinessAttachments/{attachmentId}/Link", new Dictionary<string, string>
        {
            ["OwnerType"] = AttachmentOwnerType.Project.ToString(),
            ["OwnerId"] = projectId.ToString(),
            ["Category"] = AttachmentCategory.TechnicalDocument.ToString()
        });
        linkResponse.EnsureSuccessStatusCode();

        var downloadResponse = await Http.GetAsync($"/BusinessAttachments/{attachmentId}/Project/{projectId}/DownloadUrl");
        downloadResponse.EnsureSuccessStatusCode();
        var payload = await downloadResponse.Content.ReadAsStringAsync();
        Assert.Contains("download-private", payload);
        Assert.Contains("token", payload);
        using var downloadJson = JsonDocument.Parse(payload);
        var authorizedUrl = downloadJson.RootElement.GetProperty("DownloadUrl").GetString();
        Assert.IsNotNull(authorizedUrl);
        var fileResponse = await Http.GetAsync(authorizedUrl);
        fileResponse.EnsureSuccessStatusCode();
        Assert.AreEqual("evidence", await fileResponse.Content.ReadAsStringAsync());

        await RegisterAndLoginAsync();
        var forwardedResponse = await Http.GetAsync(authorizedUrl);
        Assert.AreEqual(HttpStatusCode.Unauthorized, forwardedResponse.StatusCode);

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsTrue(await verifyDb.AttachmentLinks.AnyAsync(link => link.AttachmentId == attachmentId && link.OwnerId == projectId.ToString()));
        Assert.IsTrue(await verifyDb.AuditEntries.AnyAsync(entry => entry.Action == "AttachmentLinked"));
        Assert.IsTrue(await verifyDb.OutboxMessages.AnyAsync(message => message.Type == "AttachmentLinked"));
    }

    [TestMethod]
    public async Task ProjectOutsiderGetsNotFoundForBusinessAttachment()
    {
        Guid attachmentId;
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var customer = await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var project = new Project
            {
                Code = "PRJ-2026-6102",
                Name = "Private Attachment Project",
                Type = ProjectType.Internal,
                CustomerId = customer.Id,
                CreatedById = admin.Id
            };
            var attachment = new Attachment
            {
                StoragePath = $"business-attachments/{admin.Id}/private.txt",
                OriginalFileName = "private.txt",
                ContentType = "text/plain",
                Size = 7,
                Sha256 = new string('a', 64)
            };
            db.AddRange(project, attachment);
            await db.SaveChangesAsync();
            db.AttachmentLinks.Add(new AttachmentLink
            {
                AttachmentId = attachment.Id,
                OwnerType = AttachmentOwnerType.Project,
                OwnerId = project.Id.ToString(),
                Category = AttachmentCategory.General,
                CreatedById = admin.Id,
                CreatedByDisplayName = admin.DisplayName
            });
            await db.SaveChangesAsync();
            attachmentId = attachment.Id;
            projectId = project.Id;
        }

        await RegisterAndLoginAsync();
        var response = await Http.GetAsync($"/BusinessAttachments/{attachmentId}/Project/{projectId}/DownloadUrl");
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task ReceiptAndReceivableAttachmentsUseFinancePermissionsForReadAndLink()
    {
        await LoginAsAdmin();
        Guid receiptId;
        Guid receivableId;
        Guid receiptAttachmentId;
        Guid receivableAttachmentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "ACL Company", EntityCode = $"ACL-{Guid.NewGuid():N}"[..30], BaseCurrency = "CNY" };
            var customer = await db.Customers.FirstAsync();
            var project = new Project { Code = $"ACL-{Guid.NewGuid():N}"[..30], Name = "ACL Project", Type = ProjectType.Internal,
                Status = ProjectStatus.Active, CustomerId = customer.Id, OwningCompanyEntity = company, Currency = "CNY", CreatedById = admin.Id };
            var contract = new SalesContract { ContractNo = $"ACL-{Guid.NewGuid():N}"[..30], Name = "ACL", ProjectId = project.Id,
                SellerCompanyEntityId = company.Id, CustomerId = customer.Id, Currency = "CNY", ContractAmount = 10m };
            var application = new InvoiceApplication { ApplicationNo = $"ACL-{Guid.NewGuid():N}"[..30], SalesContract = contract,
                ApplicantId = admin.Id, ApplicantDisplayName = admin.DisplayName, RequestedAmount = 10m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date };
            var invoice = new SalesInvoice { InvoiceNo = $"ACL-{Guid.NewGuid():N}"[..30], SalesContract = contract, InvoiceApplication = application,
                SellerCompanyEntityId = company.Id, CustomerId = customer.Id, InvoiceDate = DateTime.UtcNow.Date, DueDate = DateTime.UtcNow.Date,
                Currency = "CNY", GrossAmount = 10m, Status = SalesInvoiceStatus.Issued };
            var account = new FinanceAccount { AccountName = "ACL bank", AccountType = FinanceAccountType.Asset, CompanyEntityId = company.Id, Currency = "CNY" };
            var receivable = new Receivable { SalesInvoice = invoice, ProjectId = project.Id, CustomerId = customer.Id, Currency = "CNY", OriginalAmount = 10m, DueDate = DateTime.UtcNow.Date };
            var receipt = new Receipt { ReceiptNo = $"ACL-{Guid.NewGuid():N}"[..30], CompanyEntityId = company.Id, CustomerId = customer.Id,
                FinanceAccount = account, Amount = 10m, Currency = "CNY", ReceivedAt = DateTime.UtcNow, CreatedById = admin.Id };
            var receiptAttachment = new Attachment { StoragePath = $"business-attachments/{admin.Id}/receipt-acl.txt", OriginalFileName = "receipt.txt", ContentType = "text/plain", Size = 7, Sha256 = new string('b', 64) };
            var receivableAttachment = new Attachment { StoragePath = $"business-attachments/{admin.Id}/receivable-acl.txt", OriginalFileName = "invoice.txt", ContentType = "text/plain", Size = 7, Sha256 = new string('c', 64) };
            db.AddRange(receivable, receipt, receiptAttachment, receivableAttachment);
            await db.SaveChangesAsync();
            db.AttachmentLinks.AddRange(
                new AttachmentLink { AttachmentId = receiptAttachment.Id, OwnerType = AttachmentOwnerType.Receipt, OwnerId = receipt.Id.ToString(), Category = AttachmentCategory.Receipt, CreatedById = admin.Id, CreatedByDisplayName = admin.DisplayName },
                new AttachmentLink { AttachmentId = receivableAttachment.Id, OwnerType = AttachmentOwnerType.Receivable, OwnerId = receivable.Id.ToString(), Category = AttachmentCategory.Invoice, CreatedById = admin.Id, CreatedByDisplayName = admin.DisplayName });
            await db.SaveChangesAsync();
            receiptId = receipt.Id; receivableId = receivable.Id; receiptAttachmentId = receiptAttachment.Id; receivableAttachmentId = receivableAttachment.Id;
        }
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync($"/BusinessAttachments/{receiptAttachmentId}/Receipt/{receiptId}/DownloadUrl")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync($"/BusinessAttachments/{receivableAttachmentId}/Receivable/{receivableId}/DownloadUrl")).StatusCode);
        var storage = GetService<StorageService>();
        string adminId;
        using (var scope = Server.Services.CreateScope())
            adminId = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().Users.SingleAsync(user => user.UserName == "admin")).Id;
        await using var stream = new MemoryStream("new evidence"u8.ToArray());
        var linkPath = $"business-attachments/{adminId}/link-acl.txt";
        await storage.SaveFromStream(linkPath, stream, isVault: true);
        var register = await PostForm("/BusinessAttachments/Register", new Dictionary<string, string> { ["StoragePath"] = linkPath, ["OriginalFileName"] = "link.txt", ["ContentType"] = "text/plain" });
        register.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await register.Content.ReadAsStringAsync());
        var linkAttachmentId = json.RootElement.GetProperty("Id").GetGuid();
        Assert.AreEqual(HttpStatusCode.OK, (await PostForm($"/BusinessAttachments/{linkAttachmentId}/Link", new Dictionary<string, string>
        {
            ["OwnerType"] = AttachmentOwnerType.Receipt.ToString(), ["OwnerId"] = receiptId.ToString(), ["Category"] = AttachmentCategory.Receipt.ToString()
        })).StatusCode);

        await RegisterAndLoginAsync();
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/BusinessAttachments/{receiptAttachmentId}/Receipt/{receiptId}/DownloadUrl")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/BusinessAttachments/{receivableAttachmentId}/Receivable/{receivableId}/DownloadUrl")).StatusCode);
    }

    [TestMethod]
    public async Task BusinessUploadGrantCannotBeUsedByAnotherAuthenticatedUser()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/BusinessAttachments/UploadUrl?maxSizeInMb=1");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var uploadUrl = json.RootElement.GetProperty("UploadUrl").GetString();
        Assert.IsNotNull(uploadUrl);

        await RegisterAndLoginAsync();
        var request = new MultipartFormDataContent
        {
            { new StringContent("content"), "file", "stolen.txt" }
        };
        var uploadResponse = await Http.PostAsync(uploadUrl, request);
        Assert.AreEqual(HttpStatusCode.Unauthorized, uploadResponse.StatusCode);
    }

    [TestMethod]
    public async Task BusinessUploadResponseDownloadUrlCannotBeForwarded()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/BusinessAttachments/UploadUrl?maxSizeInMb=1");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var uploadUrl = json.RootElement.GetProperty("UploadUrl").GetString();
        Assert.IsNotNull(uploadUrl);
        var request = new MultipartFormDataContent
        {
            { new StringContent("content"), "file", "bound.pdf" }
        };
        var uploadResponse = await Http.PostAsync(uploadUrl, request);
        uploadResponse.EnsureSuccessStatusCode();
        using var uploadJson = JsonDocument.Parse(await uploadResponse.Content.ReadAsStringAsync());
        var directUrl = uploadJson.RootElement.GetProperty("InternetPath").GetString();
        Assert.IsNotNull(directUrl);

        await RegisterAndLoginAsync();
        var forwardedResponse = await Http.GetAsync(directUrl);
        Assert.AreEqual(HttpStatusCode.Unauthorized, forwardedResponse.StatusCode);
    }

    [TestMethod]
    public async Task BusinessUploadGrantRequiresAuthentication()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/BusinessAttachments/UploadUrl?maxSizeInMb=1");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var uploadUrl = json.RootElement.GetProperty("UploadUrl").GetString();
        Assert.IsNotNull(uploadUrl);

        var anonymous = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var request = new MultipartFormDataContent
        {
            { new StringContent("content"), "file", "anonymous.txt" }
        };
        var uploadResponse = await anonymous.PostAsync(new Uri(Http.BaseAddress!, uploadUrl), request);
        Assert.AreEqual(HttpStatusCode.Unauthorized, uploadResponse.StatusCode);
    }
}
