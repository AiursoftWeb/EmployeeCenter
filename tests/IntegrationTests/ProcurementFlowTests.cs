using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Sqlite;
using Aiursoft.WebTools.Abstractions.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ProcurementFlowTests : TestBase
{
    private DirectoryInfo? _databaseDirectory;

    public TestContext TestContext { get; set; } = null!;

    protected override async Task<IHost> CreateHostAsync()
    {
        if (TestContext.TestName != nameof(PurchaseOrderAcceptancePayableAndPaymentHttpFlowWorks))
            return await base.CreateHostAsync();

        _databaseDirectory = Directory.CreateTempSubdirectory("ec-procurement-http-");
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_databaseDirectory.FullName, "app.db"),
            Pooling = false
        };
        return await AppAsync<SqliteProcurementStartup>([$"--ProcurementTestConnection={connection}"], port: Port);
    }

    public override async Task CleanServer()
    {
        try { await base.CleanServer(); }
        finally { _databaseDirectory?.Delete(recursive: true); }
    }

    public sealed class SqliteProcurementStartup : Startup, IWebStartup
    {
        void IWebStartup.ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
        {
            base.ConfigureServices(configuration, environment, services);
            services.RemoveAll<EmployeeCenterDbContext>();
            services.AddDbContext<SqliteContext>(options => options.UseSqlite(configuration["ProcurementTestConnection"]!));
            services.AddScoped<EmployeeCenterDbContext>(provider => provider.GetRequiredService<SqliteContext>());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PurchaseOrderAcceptancePayableAndPaymentHttpFlowWorks(bool withAdvance)
    {
        var total = withAdvance ? 99m : 300m;
        var advanceAmount = withAdvance ? 9.90m : 0m;
        var tail = total - advanceAmount;
        var cashierEmail = $"procurement-cashier-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        var requesterEmail = $"procurement-requester-{Guid.NewGuid():N}@aiursoft.com";
        var managerEmail = $"procurement-manager-{Guid.NewGuid():N}@aiursoft.com";
        string requesterId;
        int companyId;
        int supplierId;
        int costObjectId;
        int bankId;
        int payableAccountId;
        int advanceAccountId;
        string cashierId;
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var requester = UserFor(requesterEmail, "HTTP Procurement Requester");
            var manager = UserFor(managerEmail, "HTTP Procurement Manager");
            Assert.IsTrue((await userManager.CreateAsync(requester, password)).Succeeded);
            Assert.IsTrue((await userManager.CreateAsync(manager, password)).Succeeded);
            requesterId = requester.Id;
            var cashier = UserFor(cashierEmail, "Independent payment registrar");
            Assert.IsTrue((await userManager.CreateAsync(cashier, password)).Succeeded);
            cashierId = cashier.Id;
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = cashier.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecutePayments });
            db.UserClaims.AddRange(
                new IdentityUserClaim<string> { UserId = manager.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecuteProcurement },
                new IdentityUserClaim<string> { UserId = requester.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseOrders },
                new IdentityUserClaim<string> { UserId = requester.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePayments },
                new IdentityUserClaim<string> { UserId = requester.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanViewPayables },
                new IdentityUserClaim<string> { UserId = requester.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanAcceptDeliveries });
            var company = new CompanyEntity { CompanyName = "HTTP Procurement Company", EntityCode = $"HPC-{Guid.NewGuid():N}", CustomerCode = $"HPC-C-{Guid.NewGuid():N}", CanOwnProjects = true, CanBeCustomer = true };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "HTTP Procurement Internal", CompanyEntity = company };
            var project = new Project
            {
                Code = $"HPP-{Guid.NewGuid():N}"[..20], Name = "HTTP Procurement Project",
                Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active,
                Customer = customer, OwningCompanyEntity = company, ManagerId = manager.Id, Currency = "CNY"
            };
            var costObject = new CostObject { Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project, CompanyEntity = company, Currency = "CNY", Project = project };
            project.CostObject = costObject;
            project.Members.Add(new ProjectMember { UserId = requester.Id, UserDisplayName = requester.DisplayName, Role = ProjectMemberRole.Member });
            var supplier = new Supplier { Code = $"SUP-{Guid.NewGuid():N}"[..20], LegalName = "HTTP Supplier", BankName = "HTTP fixture bank", BankAccountName = "HTTP Supplier", BankAccount = "TEST-ONLY-1234" };
            var bank = new FinanceAccount { AccountName = "HTTP Procurement Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY" };
            var payableAccount = new FinanceAccount { AccountName = "HTTP Accounts Payable", AccountType = FinanceAccountType.Liability, CompanyEntity = company, Currency = "CNY" };
            var advanceAccount = new FinanceAccount { AccountName = "HTTP Supplier Advance", AccountType = FinanceAccountType.Asset,
                CompanyEntity = company, Currency = "CNY", IsSupplierAdvanceAccount = true };
            db.AddRange(project, supplier, bank, payableAccount, advanceAccount);
            await db.SaveChangesAsync();
            advanceAccountId = advanceAccount.Id;
            companyId = company.Id; supplierId = supplier.Id; costObjectId = costObject.Id; bankId = bank.Id; payableAccountId = payableAccount.Id;
        }

        await LoginAsAsync(requesterEmail, password);
        var create = await PostForm("/PurchaseOrders/Create", new Dictionary<string, string>
        {
            ["BuyerCompanyEntityId"] = companyId.ToString(), ["SupplierId"] = supplierId.ToString(), ["Currency"] = "CNY", ["Purpose"] = "HTTP equipment purchase"
        });
        Assert.AreEqual(HttpStatusCode.Found, create.StatusCode);
        Guid orderId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            orderId = await db.PurchaseOrders.Where(item => item.RequestedById == requesterId && item.Purpose == "HTTP equipment purchase").Select(item => item.Id).SingleAsync();
        }
        var overPrecision = await PostForm($"/PurchaseOrders/AddLine/{orderId}", new Dictionary<string, string>
        {
            ["Description"] = "Crafted overprecision", ["Quantity"] = "1", ["UnitPrice"] = "1.234", ["__Invariant"] = "UnitPrice", ["CostObjectId"] = costObjectId.ToString()
        }, tokenUrl: $"/PurchaseOrders/Details/{orderId}");
        Assert.AreEqual(HttpStatusCode.Found, overPrecision.StatusCode);
        Assert.AreEqual($"/PurchaseOrders/Details/{orderId}", overPrecision.Headers.Location?.ToString());
        var addLine = await PostForm($"/PurchaseOrders/AddLine/{orderId}", new Dictionary<string, string>
        {
            ["Description"] = "GPU server", ["Specification"] = "1U", ["Quantity"] = "1", ["UnitPrice"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture), ["__Invariant"] = "UnitPrice", ["CostObjectId"] = costObjectId.ToString()
        }, tokenUrl: $"/PurchaseOrders/Details/{orderId}");
        Assert.AreEqual(HttpStatusCode.Found, addLine.StatusCode);
        long version;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            version = await db.PurchaseOrders.Where(item => item.Id == orderId).Select(item => item.Version).SingleAsync();
        }
        var submit = await PostForm($"/PurchaseOrders/Submit/{orderId}", new Dictionary<string, string> { ["version"] = version.ToString() }, tokenUrl: $"/PurchaseOrders/Details/{orderId}");
        Assert.AreEqual(HttpStatusCode.Found, submit.StatusCode);

        long managerTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            managerTaskId = await db.PurchaseOrderApprovalTasks.Where(item => item.PurchaseOrderId == orderId && item.StepType == PurchaseOrderApprovalStepType.ProjectManager).Select(item => item.Id).SingleAsync();
        }
        await LoginAsAsync(managerEmail, password);
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/PurchaseOrders/Act", new Dictionary<string, string>
        {
            ["TaskId"] = managerTaskId.ToString(), ["Action"] = PurchaseOrderApprovalTaskStatus.Approved.ToString(), ["Comment"] = "Approved"
        }, tokenUrl: $"/PurchaseOrders/Details/{orderId}")).StatusCode);

        await LoginAsAdmin();
        long financeTaskId;
        long procurementTaskId;
        long lineId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            procurementTaskId = await db.PurchaseOrderApprovalTasks.Where(item => item.PurchaseOrderId == orderId && item.StepType == PurchaseOrderApprovalStepType.Procurement).Select(item => item.Id).SingleAsync();
        }
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/PurchaseOrders/Act", new Dictionary<string, string>
        {
            ["TaskId"] = procurementTaskId.ToString(), ["Action"] = PurchaseOrderApprovalTaskStatus.Approved.ToString(), ["Comment"] = "Procurement approved"
        }, tokenUrl: $"/PurchaseOrders/Details/{orderId}")).StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            financeTaskId = await db.PurchaseOrderApprovalTasks.Where(item => item.PurchaseOrderId == orderId && item.StepType == PurchaseOrderApprovalStepType.Finance).Select(item => item.Id).SingleAsync();
        }
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/PurchaseOrders/Act", new Dictionary<string, string>
        {
            ["TaskId"] = financeTaskId.ToString(), ["Action"] = PurchaseOrderApprovalTaskStatus.Approved.ToString(), ["Comment"] = "Finance approved"
        }, tokenUrl: $"/PurchaseOrders/Details/{orderId}")).StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var order = await db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == orderId);
            lineId = order.Lines.Single().Id;
        }
        Guid? advanceId = null;
        if (withAdvance)
            advanceId = await RegisterTestAdvanceAsync(orderId, advanceAmount, tail, bankId, advanceAccountId,
                requesterEmail, managerEmail, cashierEmail, cashierId, password);
        await LoginAsAsync(requesterEmail, password);
        var acceptanceRequesterToken = await GetAntiCsrfToken($"/PurchaseOrders/Details/{orderId}");
        var storage = GetService<Aiursoft.EmployeeCenter.Services.FileStorage.StorageService>();
        var invalidEvidencePath = $"business-attachments/{requesterId}/{Guid.NewGuid():N}.pdf";
        await using (var stream = new MemoryStream("%PDF-1.4 not a receipt photo"u8.ToArray())) await storage.SaveFromStream(invalidEvidencePath, stream, isVault: true);
        var invalidApplication = await PostForm("/PurchaseOrders/SubmitAcceptanceApplication", new Dictionary<string, string>
        {
            ["PurchaseOrderId"] = orderId.ToString(), ["Lines[0].PurchaseOrderLineId"] = lineId.ToString(), ["Lines[0].ReceivedQuantity"] = "1",
            ["AcceptedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["Note"] = "Received", ["IsCompleteReceiptDeclared"] = "true", ["ReceiptPhotoStoragePath"] = invalidEvidencePath,
            ["__RequestVerificationToken"] = acceptanceRequesterToken
        }, includeToken: false);
        Assert.AreEqual(HttpStatusCode.Found, invalidApplication.StatusCode);
        Assert.AreEqual($"/PurchaseOrders/Details/{orderId}", invalidApplication.Headers.Location?.ToString());
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(0, await db.DeliveryAcceptances.CountAsync(item => item.PurchaseOrderId == orderId));
            Assert.AreEqual(0, await db.PurchaseOrderDeliveryClaims.CountAsync());
            Assert.AreEqual(0, await db.AttachmentLinks.CountAsync(item => item.OwnerType == AttachmentOwnerType.DeliveryAcceptance));
        }

        var evidencePath = $"business-attachments/{requesterId}/{Guid.NewGuid():N}.jpg";
        var notePath = $"business-attachments/{requesterId}/{Guid.NewGuid():N}.pdf";
        await using (var stream = new MemoryStream(TestJpegBytes)) await storage.SaveFromStream(evidencePath, stream, isVault: true);
        await using (var stream = new MemoryStream("%PDF-1.4 delivery note"u8.ToArray())) await storage.SaveFromStream(notePath, stream, isVault: true);
        var photoOnlyApplication = await PostForm("/PurchaseOrders/SubmitAcceptanceApplication", new Dictionary<string, string>
        {
            ["PurchaseOrderId"] = orderId.ToString(), ["Lines[0].PurchaseOrderLineId"] = lineId.ToString(), ["Lines[0].ReceivedQuantity"] = "1",
            ["AcceptedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["Note"] = "Received", ["IsCompleteReceiptDeclared"] = "true", ["ReceiptPhotoStoragePath"] = evidencePath,
            ["__RequestVerificationToken"] = acceptanceRequesterToken
        }, includeToken: false);
        Assert.AreEqual(HttpStatusCode.Found, photoOnlyApplication.StatusCode);
        var pdfOnlyApplication = await PostForm("/PurchaseOrders/SubmitAcceptanceApplication", new Dictionary<string, string>
        {
            ["PurchaseOrderId"] = orderId.ToString(), ["Lines[0].PurchaseOrderLineId"] = lineId.ToString(), ["Lines[0].ReceivedQuantity"] = "1",
            ["AcceptedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["Note"] = "Received", ["IsCompleteReceiptDeclared"] = "true", ["DeliveryNoteStoragePath"] = notePath,
            ["__RequestVerificationToken"] = acceptanceRequesterToken
        }, includeToken: false);
        Assert.AreEqual(HttpStatusCode.Found, pdfOnlyApplication.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.Attachments.Add(new Attachment { StoragePath = notePath, OriginalFileName = Path.GetFileName(notePath), Sha256 = new string('a', 64) });
            await db.SaveChangesAsync();
        }
        var failedAtomicApplication = await PostForm("/PurchaseOrders/SubmitAcceptanceApplication", new Dictionary<string, string>
        {
            ["PurchaseOrderId"] = orderId.ToString(), ["Lines[0].PurchaseOrderLineId"] = lineId.ToString(), ["Lines[0].ReceivedQuantity"] = "1",
            ["AcceptedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["Note"] = "Received", ["IsCompleteReceiptDeclared"] = "true", ["ReceiptPhotoStoragePath"] = evidencePath, ["DeliveryNoteStoragePath"] = notePath,
            ["__RequestVerificationToken"] = acceptanceRequesterToken
        }, includeToken: false);
        Assert.AreEqual(HttpStatusCode.Found, failedAtomicApplication.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(0, await db.DeliveryAcceptances.CountAsync(item => item.PurchaseOrderId == orderId));
            Assert.AreEqual(0, await db.PurchaseOrderDeliveryClaims.CountAsync());
            Assert.AreEqual(0, await db.AttachmentLinks.CountAsync(item => item.OwnerType == AttachmentOwnerType.DeliveryAcceptance));
        }
        var submissionPhotoPath = $"business-attachments/{requesterId}/{Guid.NewGuid():N}.jpg";
        var submissionNotePath = $"business-attachments/{requesterId}/{Guid.NewGuid():N}.pdf";
        await using (var stream = new MemoryStream(TestJpegBytes)) await storage.SaveFromStream(submissionPhotoPath, stream, isVault: true);
        await using (var stream = new MemoryStream("%PDF-1.4 delivery note"u8.ToArray())) await storage.SaveFromStream(submissionNotePath, stream, isVault: true);
        var submitApplication = await PostForm("/PurchaseOrders/SubmitAcceptanceApplication", new Dictionary<string, string>
        {
            ["PurchaseOrderId"] = orderId.ToString(), ["Lines[0].PurchaseOrderLineId"] = lineId.ToString(), ["Lines[0].ReceivedQuantity"] = "1",
            ["AcceptedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["Note"] = "Received", ["IsCompleteReceiptDeclared"] = "true", ["ReceiptPhotoStoragePath"] = submissionPhotoPath, ["DeliveryNoteStoragePath"] = submissionNotePath,
            ["__RequestVerificationToken"] = acceptanceRequesterToken
        }, includeToken: false);
        Assert.AreEqual(HttpStatusCode.Found, submitApplication.StatusCode);
        Guid acceptanceId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            acceptanceId = await db.DeliveryAcceptances.Where(item => item.PurchaseOrderId == orderId).Select(item => item.Id).SingleAsync();
            Assert.AreEqual(DeliveryAcceptanceStatus.ProjectManagerReview, await db.DeliveryAcceptances.Where(item => item.Id == acceptanceId).Select(item => item.Status).SingleAsync());
            Assert.AreEqual(1, await db.PurchaseOrderDeliveryClaims.CountAsync(item => item.HeldDeliveryAcceptanceId == acceptanceId && item.ReleasedAt == null));
            var evidenceLinks = await db.AttachmentLinks.Where(item => item.OwnerType == AttachmentOwnerType.DeliveryAcceptance && item.OwnerId == acceptanceId.ToString()).ToListAsync();
            Assert.AreEqual(2, evidenceLinks.Count);
            CollectionAssert.AreEquivalent(new[] { AttachmentCategory.Receipt, AttachmentCategory.Delivery }, evidenceLinks.Select(item => item.Category).ToArray());
        }
        var myTodos = await Http.GetStringAsync("/PurchaseOrders");
        StringAssert.Contains(myTodos, "My delivery acceptance application");
        StringAssert.Contains(myTodos, "Project manager review");
        long acceptanceManagerTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            acceptanceManagerTaskId = await db.DeliveryAcceptanceApprovalTasks.Where(item => item.DeliveryAcceptanceId == acceptanceId && item.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager).Select(item => item.Id).SingleAsync();
        }
        await LoginAsAsync(managerEmail, password);
        var managerAcceptanceDetails = await Http.GetStringAsync($"/PurchaseOrders/Details/{orderId}");
        StringAssert.Contains(managerAcceptanceDetails, Path.GetFileName(submissionPhotoPath));
        StringAssert.Contains(managerAcceptanceDetails, Path.GetFileName(submissionNotePath));
        Assert.IsFalse(managerAcceptanceDetails.Contains("delivery-acceptance-application-form", StringComparison.Ordinal));
        var acceptanceManagerToken = await GetAntiCsrfToken($"/PurchaseOrders/Details/{orderId}");
        Guid photoAttachmentId;
        Guid noteAttachmentId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var evidenceLinks = await db.AttachmentLinks.Where(item => item.OwnerType == AttachmentOwnerType.DeliveryAcceptance && item.OwnerId == acceptanceId.ToString())
                .OrderBy(item => item.Category).ToListAsync();
            photoAttachmentId = evidenceLinks.Single(item => item.Category == AttachmentCategory.Receipt).AttachmentId;
            noteAttachmentId = evidenceLinks.Single(item => item.Category == AttachmentCategory.Delivery).AttachmentId;
        }
        var photoPreview = await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={photoAttachmentId}&ownerType=DeliveryAcceptance&acceptanceId={acceptanceId}");
        Assert.AreEqual(HttpStatusCode.OK, photoPreview.StatusCode);
        Assert.AreEqual("image/jpeg", photoPreview.Content.Headers.ContentType?.MediaType);
        var notePreview = await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={noteAttachmentId}&ownerType=DeliveryAcceptance&acceptanceId={acceptanceId}");
        Assert.AreEqual(HttpStatusCode.OK, notePreview.StatusCode);
        Assert.AreEqual("application/pdf", notePreview.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/PurchaseOrders/ActAcceptance", new Dictionary<string, string>
        {
            ["TaskId"] = acceptanceManagerTaskId.ToString(), ["Action"] = DeliveryAcceptanceApprovalTaskStatus.Approved.ToString(), ["Comment"] = "Approved", ["__RequestVerificationToken"] = acceptanceManagerToken
        }, includeToken: false)).StatusCode);
        await LoginAsAsync(requesterEmail, password);
        var requesterAfterManagerApproval = await Http.GetStringAsync($"/PurchaseOrders/Details/{orderId}");
        Assert.IsTrue(Regex.IsMatch(requesterAfterManagerApproval, @"<td>1(?:\.0+)?</td><td>0(?:\.0+)?</td>"),
            "The received and remaining columns must show 1 and 0 after project approval.");
        Assert.IsFalse(requesterAfterManagerApproval.Contains("delivery-acceptance-application-form", StringComparison.Ordinal));
        long acceptanceFinanceTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            acceptanceFinanceTaskId = await db.DeliveryAcceptanceApprovalTasks.Where(item => item.DeliveryAcceptanceId == acceptanceId && item.StepType == DeliveryAcceptanceApprovalStepType.Finance).Select(item => item.Id).SingleAsync();
        }
        await LoginAsAdmin();
        var acceptanceFinanceToken = await GetAntiCsrfToken($"/PurchaseOrders/Details/{orderId}");
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/PurchaseOrders/ActAcceptance", new Dictionary<string, string>
        {
            ["TaskId"] = acceptanceFinanceTaskId.ToString(), ["Action"] = DeliveryAcceptanceApprovalTaskStatus.Approved.ToString(), ["Comment"] = "Finance approved", ["__RequestVerificationToken"] = acceptanceFinanceToken
        }, includeToken: false)).StatusCode);

        Guid payableId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            payableId = await db.Payables.Where(item => item.DeliveryAcceptance!.PurchaseOrderId == orderId).Select(item => item.Id).SingleAsync();
        }
        if (advanceId.HasValue)
            await ConfirmTestOffsetAsync(advanceId.Value, payableId, advanceAmount, tail, bankId, advanceAccountId,
                payableAccountId, requesterEmail, password);
        await LoginAsAsync(managerEmail, password);
        string preparerId;
        using (var scope = Server.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            preparerId = (await users.FindByEmailAsync(managerEmail))!.Id;
        }
        var invoiceUploadUrl = storage.GetProcurementEvidenceUploadUrl($"business-attachments/{preparerId}",
            maxSizeInMb: 20, subjectUserId: preparerId);
        using var invoiceUpload = new MultipartFormDataContent();
        invoiceUpload.Add(new ByteArrayContent(TestJpegBytes), "file", "supplier-invoice.jpg");
        var invoiceUploadResponse = await Http.PostAsync(invoiceUploadUrl, invoiceUpload);
        Assert.AreEqual(HttpStatusCode.OK, invoiceUploadResponse.StatusCode);
        using var invoiceJson = System.Text.Json.JsonDocument.Parse(await invoiceUploadResponse.Content.ReadAsStringAsync());
        var invoicePath = invoiceJson.RootElement.GetProperty("Path").GetString()!;
        var preparationUrl = $"/ProcurementInvoicePreparation/Index?orderId={orderId}";
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/ProcurementInvoicePreparation/LinkInvoiceFile",
            new Dictionary<string, string> { ["orderId"] = orderId.ToString(), ["storagePath"] = invoicePath }, preparationUrl)).StatusCode);
        Guid invoiceAttachmentId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var preparer = (await users.FindByEmailAsync(managerEmail))!;
            invoiceAttachmentId = await db.AttachmentLinks.Where(item => item.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                item.OwnerId == orderId.ToString() && item.Category == AttachmentCategory.Invoice && item.RemovedAt == null)
                .Select(item => item.AttachmentId).SingleAsync();
            await scope.ServiceProvider.GetRequiredService<ProcurementInvoicePreparationService>().PrepareAsync(
                orderId, invoiceAttachmentId, $"INV-{orderId:N}", DateTime.UtcNow.Date, total, preparer);
            Assert.AreEqual(0, await db.SupplierInvoices.CountAsync(item => item.PurchaseOrderId == orderId));
        }
        await LoginAsAdmin();
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/SupplierInvoices/Register", new Dictionary<string, string>
        {
            ["PurchaseOrderId"] = orderId.ToString(), ["AttachmentId"] = invoiceAttachmentId.ToString(), ["ConfirmReviewed"] = "true"
        }, $"/SupplierInvoices/Index?orderId={orderId}")).StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var invoice = await db.SupplierInvoices.SingleAsync(item => item.PurchaseOrderId == orderId);
            Assert.IsFalse(invoice.IsUatSimulation);
            Assert.AreNotEqual(preparerId, invoice.RegisteredById);
            Assert.AreNotEqual(requesterId, invoice.RegisteredById);
            Assert.AreEqual(total, invoice.GrossAmount);
        }
        await LoginAsAsync(requesterEmail, password);
        var paymentCreate = await PostForm("/Payments/CreateForPayable", new Dictionary<string, string> { ["PayableId"] = payableId.ToString(), ["Amount"] = tail.ToString(System.Globalization.CultureInfo.InvariantCulture) }, tokenUrl: $"/Payments/CreateForPayable?payableId={payableId}");
        Assert.AreEqual(HttpStatusCode.Found, paymentCreate.StatusCode);
        Guid paymentId;
        long paymentVersion;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var payment = await db.Payments.SingleAsync(item => item.Purpose == PaymentPurpose.PayableSettlement && item.RequestedById == requesterId);
            paymentId = payment.Id; paymentVersion = payment.Version;
        }
        await LoginAsAsync(requesterEmail, password);
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/Payments/Submit/{paymentId}", new Dictionary<string, string> { ["version"] = paymentVersion.ToString() }, tokenUrl: $"/Payments/Details/{paymentId}")).StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            managerTaskId = await db.PaymentApprovalTasks.Where(item => item.PaymentId == paymentId && item.StepType == PaymentApprovalStepType.ProjectManager).Select(item => item.Id).SingleAsync();
        }
        await LoginAsAsync(managerEmail, password);
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/Payments/Act", new Dictionary<string, string> { ["TaskId"] = managerTaskId.ToString(), ["Action"] = "Approved", ["Comment"] = "Approved" }, tokenUrl: $"/Payments/Details/{paymentId}")).StatusCode);
        await LoginAsAdmin();
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            financeTaskId = await db.PaymentApprovalTasks.Where(item => item.PaymentId == paymentId && item.StepType == PaymentApprovalStepType.Finance).Select(item => item.Id).SingleAsync();
        }
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/Payments/Act", new Dictionary<string, string> { ["TaskId"] = financeTaskId.ToString(), ["Action"] = "Approved", ["Comment"] = "Approved" }, tokenUrl: $"/Payments/Details/{paymentId}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm($"/Payments/Execute/{paymentId}", new Dictionary<string, string> { ["sourceAccountId"] = bankId.ToString(), ["destinationAccountId"] = payableAccountId.ToString(), ["RecipientVerified"] = "true" }, tokenUrl: "/Payments/Create")).StatusCode);

        await LoginAsAsync(cashierEmail, password);
        var detail = $"/Payments/Details/{paymentId}";
        var page = WebUtility.HtmlDecode(await Http.GetStringAsync(detail));
        Assert.Contains("payable-voucher-form", page);
        Assert.DoesNotContain("name=\"BankTransferReference\"", page);
        var form = new Dictionary<string, string>
        {
            ["sourceAccountId"] = bankId.ToString(), ["destinationAccountId"] = payableAccountId.ToString(),
            ["RecipientVerified"] = "true"
        };
        var missingVoucher = await PostForm($"/Payments/Execute/{paymentId}", form, tokenUrl: detail);
        Assert.AreEqual(HttpStatusCode.BadRequest, missingVoucher.StatusCode);
        Assert.Contains("Upload the original payment voucher", await missingVoucher.Content.ReadAsStringAsync());
        form["PaymentVoucherPath"] = invoicePath;
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm($"/Payments/Execute/{paymentId}", form, tokenUrl: detail)).StatusCode);
        var renderedVoucherUrl = Regex.Match(page, "uploadUrl: '([^']+)'");
        Assert.IsTrue(renderedVoucherUrl.Success, "The registration form must render its private upload grant.");
        var voucherUrl = renderedVoucherUrl.Groups[1].Value;
        Assert.StartsWith($"/upload-private/business-attachments/{cashierId}/payable-payments/{paymentId:D}?token=", voucherUrl);
        using var voucherUpload = new MultipartFormDataContent();
        voucherUpload.Add(new ByteArrayContent(TestJpegBytes), "file", "payment-receipt.jpg");
        var voucherResponse = await Http.PostAsync(voucherUrl, voucherUpload);
        Assert.AreEqual(HttpStatusCode.OK, voucherResponse.StatusCode);
        using var voucherJson = System.Text.Json.JsonDocument.Parse(await voucherResponse.Content.ReadAsStringAsync());
        form["PaymentVoucherPath"] = voucherJson.RootElement.GetProperty("Path").GetString()!;
        using (var unposted = Server.Services.CreateScope())
        {
            var db = unposted.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(withAdvance ? 1 : 0, await db.Transactions.CountAsync(t => t.SourceAccountId == bankId));
        }
        var posted = await PostForm($"/Payments/Execute/{paymentId}", form, tokenUrl: detail);
        Assert.AreEqual(HttpStatusCode.Found, posted.StatusCode, await posted.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm($"/Payments/Execute/{paymentId}", form, tokenUrl: detail)).StatusCode);
        var preview = await Http.GetAsync($"/Payments/PreviewVoucher/{paymentId}");
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
        Assert.AreEqual("image/jpeg", preview.Content.Headers.ContentType?.MediaType);
        await LoginAsAdmin();
        using var dashboardPage = await Http.GetAsync($"/Ledger/Dashboard/{companyId}?accountId={bankId}");
        Assert.AreEqual(HttpStatusCode.OK, dashboardPage.StatusCode);
        var dashboard = await Http.GetFromJsonAsync<List<Aiursoft.EmployeeCenter.Models.LedgerViewModels.TransactionDto>>(
            $"/Ledger/DashboardTransactionsApi?id={companyId}&accountId={bankId}");
        Assert.IsNotNull(dashboard);

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var recorded = await verifyDb.Payments.SingleAsync(p => p.Id == paymentId);
        Assert.IsNull(recorded.BankTransferReference);
        Assert.AreEqual(form["PaymentVoucherPath"], recorded.PaymentVoucherPath);
        var ledger = await verifyDb.Transactions.SingleAsync(t => t.Id == recorded.LedgerTransactionId);
        Assert.AreEqual(recorded.LedgerTransactionId, ledger.Id);
        Assert.AreEqual(tail, ledger.Amount);
        Assert.AreEqual(bankId, ledger.SourceAccountId);
        Assert.AreEqual(payableAccountId, ledger.DestinationAccountId);
        Assert.AreEqual(withAdvance ? 2 : 1, dashboard.Count);
        Assert.AreEqual(total, dashboard.Sum(t => t.Amount));
        Assert.AreEqual(tail, dashboard.Single(t => t.Id == ledger.Id).Amount);
        if (advanceId.HasValue)
        {
            var advance = await verifyDb.SupplierPrepayments.SingleAsync(p => p.Id == advanceId);
            Assert.AreEqual(advanceAmount, dashboard.Single(t => t.Id == advance.LedgerTransactionId).Amount);
            Assert.AreEqual(advanceAmount, advance.OffsetAmount);
        }
        Assert.AreEqual(total, await verifyDb.Payables.Where(p => p.Id == payableId).Select(p => p.SettledAmount).SingleAsync());
        Assert.AreEqual(PayableStatus.Settled, await verifyDb.Payables.Where(item => item.Id == payableId).Select(item => item.Status).SingleAsync());
        Assert.AreEqual(total, await verifyDb.ProjectCosts.Where(item => item.SourceType == ProjectCostSourceType.DeliveryAcceptance && item.Status == ProjectCostStatus.Actual).SumAsync(item => item.Amount));
        Assert.AreEqual(0, await verifyDb.ProjectCosts.CountAsync(item => item.SourceType == ProjectCostSourceType.DirectPayment && item.SourceId == paymentId.ToString()));
    }

    private async Task<Guid> RegisterTestAdvanceAsync(Guid orderId, decimal amount, decimal tail, int bankId, int advanceAccountId,
        string requesterEmail, string managerEmail, string registrarEmail, string registrarId, string password)
    {
        Guid milestoneId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var order = await db.PurchaseOrders.SingleAsync(o => o.Id == orderId);
            var projectId = await db.Projects.Where(p => p.OwningCompanyEntityId == order.BuyerCompanyEntityId)
                .Select(p => p.Id).SingleAsync();
            // Start the payment part with an already-approved arrangement. Order approval was exercised above.
            var contract = new PurchaseContract
            {
                ContractNo = $"TEST-STAGED-{orderId:N}", Name = "Approved test arrangement", Currency = order.Currency,
                ContractAmount = order.TotalAmount, Status = PurchaseContractStatus.Active, ProjectId = projectId,
                SupplierId = order.SupplierId, BuyerCompanyEntityId = order.BuyerCompanyEntityId,
                PaymentTiming = ContractPaymentTiming.Staged, RequiresOwnerConfirmation = true, OwnerConfirmedAt = DateTime.UtcNow
            };
            var milestone = new PurchaseContractPaymentMilestone
            {
                PurchaseContract = contract, PurchaseOrderId = orderId, Amount = amount, Trigger = "Before delivery",
                PaymentTiming = ContractPaymentTiming.BeforeDelivery, InvoiceRequirementConfirmed = true
            };
            var tailMilestone = new PurchaseContractPaymentMilestone
            {
                PurchaseContract = contract, PurchaseOrderId = orderId, Amount = tail, Trigger = "After acceptance",
                PaymentTiming = ContractPaymentTiming.AfterAcceptance, InvoiceRequirementConfirmed = true, RequiresInvoiceBeforePayment = true
            };
            db.AddRange(milestone, tailMilestone);
            order.PurchaseContract = contract;
            await db.SaveChangesAsync();
            milestoneId = milestone.Id;
        }

        await LoginAsAsync(requesterEmail, password);
        var request = await PostForm("/SupplierPrepayments/Request", new() { ["milestoneId"] = milestoneId.ToString() }, "/SupplierPrepayments");
        Assert.AreEqual(HttpStatusCode.Found, request.StatusCode, await request.Content.ReadAsStringAsync());
        Guid advanceId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            advanceId = await db.SupplierPrepayments.Where(p => p.MilestoneId == milestoneId).Select(p => p.Id).SingleAsync();
        }
        var details = $"/SupplierPrepayments/Details/{advanceId}";
        await LoginAsAsync(managerEmail, password);
        await PostSuccessfulFormAsync($"/SupplierPrepayments/Approve/{advanceId}", new() { ["step"] = "ProjectManager" }, details);
        await LoginAsAdmin();
        await PostSuccessfulFormAsync($"/SupplierPrepayments/Approve/{advanceId}", new() { ["step"] = "Finance" }, details);
        await AssertBankOutflowAsync(bankId);

        await LoginAsAsync(registrarEmail, password);
        var page = await Http.GetStringAsync(details);
        var uploadGrant = Regex.Match(page, "fetch\\((\"[^\"]+\"), \\{ method: 'POST'");
        Assert.IsTrue(uploadGrant.Success, "The approved advance must offer a private upload grant.");
        var uploadUrl = System.Text.Json.JsonSerializer.Deserialize<string>(uploadGrant.Groups[1].Value)!;
        Assert.StartsWith($"/upload-private/business-attachments/{registrarId}/supplier-prepayments/{advanceId:D}?token=", uploadUrl);
        using var file = new MultipartFormDataContent();
        file.Add(new ByteArrayContent(TestJpegBytes), "file", "isolated-advance-receipt.jpg");
        using var uploadResponse = await Http.PostAsync(uploadUrl, file);
        Assert.AreEqual(HttpStatusCode.OK, uploadResponse.StatusCode);
        using var json = System.Text.Json.JsonDocument.Parse(await uploadResponse.Content.ReadAsStringAsync());
        var form = new Dictionary<string, string>
        {
            ["SourceAccountId"] = bankId.ToString(), ["AdvanceAccountId"] = advanceAccountId.ToString(),
            ["VoucherPath"] = json.RootElement.GetProperty("Path").GetString()!
        };
        var route = $"/SupplierPrepayments/Execute/{advanceId}";
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm(route, form, details)).StatusCode);
        await AssertBankOutflowAsync(bankId);
        form["RecipientVerified"] = "true";
        await PostSuccessfulFormAsync(route, form, details);
        AssertRedirect(await PostForm(route, form, details), "/Error/Code403", exact: false);
        await AssertBankOutflowAsync(bankId, amount);
        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var paid = await verifyDb.SupplierPrepayments.SingleAsync(p => p.Id == advanceId);
        Assert.AreEqual(SupplierPrepaymentStatus.Paid, paid.Status);
        Assert.IsNull(paid.BankTransferReference);
        Assert.AreEqual(form["VoucherPath"], paid.PaymentVoucherPath);
        Assert.AreEqual(advanceAccountId, paid.AdvanceAccountId);
        return advanceId;
    }

    private async Task ConfirmTestOffsetAsync(Guid advanceId, Guid payableId, decimal amount, decimal tail, int bankId,
        int advanceAccountId, int payableAccountId, string requesterEmail, string password)
    {
        var details = $"/SupplierPrepayments/Details/{advanceId}";
        await LoginAsAsync(requesterEmail, password);
        await PostSuccessfulFormAsync($"/SupplierPrepayments/ProposeOffset/{advanceId}", new()
        {
            ["PayableId"] = payableId.ToString(), ["Amount"] = amount.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }, details);
        Guid offsetId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            offsetId = await db.SupplierAdvanceOffsets.Where(o => o.PrepaymentId == advanceId).Select(o => o.Id).SingleAsync();
        }
        var form = new Dictionary<string, string>
        {
            ["offsetId"] = offsetId.ToString(), ["AdvanceAccountId"] = advanceAccountId.ToString(),
            ["PayableAccountId"] = payableAccountId.ToString()
        };
        await LoginAsAdmin();
        await PostSuccessfulFormAsync($"/SupplierPrepayments/ConfirmOffset/{advanceId}", form, details);
        await AssertBankOutflowAsync(bankId, amount);
        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var payable = await verifyDb.Payables.SingleAsync(p => p.Id == payableId);
        Assert.AreEqual(amount + tail, payable.OriginalAmount);
        Assert.AreEqual(tail, payable.OriginalAmount - payable.SettledAmount);
        var offset = await verifyDb.SupplierAdvanceOffsets.SingleAsync(o => o.Id == offsetId);
        Assert.AreEqual(SupplierAdvanceOffsetStatus.Confirmed, offset.Status);
        var transaction = await verifyDb.Transactions.SingleAsync(t => t.Id == offset.LedgerTransactionId);
        Assert.AreEqual(advanceAccountId, transaction.SourceAccountId);
        Assert.AreEqual(payableAccountId, transaction.DestinationAccountId);
        Assert.AreEqual(amount, transaction.Amount);
    }

    private async Task AssertBankOutflowAsync(int bankId, params decimal[] amounts)
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var transactions = await db.Transactions.Where(t => t.SourceAccountId == bankId).Select(t => t.Amount).ToListAsync();
        CollectionAssert.AreEquivalent(amounts, transactions);
    }

    private async Task PostSuccessfulFormAsync(string route, Dictionary<string, string> form, string tokenUrl)
    {
        using var response = await PostForm(route, form, tokenUrl);
        AssertRedirect(response, tokenUrl);
    }

    [TestMethod]
    public async Task PurchaseOrderAttachmentsUseVaultAndObjectAcl()
    {
        const string password = "Test-Password-123";
        var requesterEmail = $"procurement-file-owner-{Guid.NewGuid():N}@aiursoft.com";
        var managerEmail = $"procurement-file-manager-{Guid.NewGuid():N}@aiursoft.com";
        var outsiderEmail = $"procurement-file-outsider-{Guid.NewGuid():N}@aiursoft.com";
        Guid orderId;
        string requesterId;
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var requester = UserFor(requesterEmail, "Procurement File Owner");
            var manager = UserFor(managerEmail, "Procurement File Manager");
            var outsider = UserFor(outsiderEmail, "Procurement File Outsider");
            foreach (var user in new[] { requester, manager, outsider }) Assert.IsTrue((await userManager.CreateAsync(user, password)).Succeeded);
            requesterId = requester.Id;
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = requester.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseOrders });
            var company = new CompanyEntity { CompanyName = "Procurement File Company", EntityCode = $"PFC-{Guid.NewGuid():N}" };
            var supplier = new Supplier { Code = $"PFS-{Guid.NewGuid():N}"[..20], LegalName = "File Supplier" };
            var order = new PurchaseOrder
            {
                OrderNo = $"PO-FILE-{Guid.NewGuid():N}"[..28], BuyerCompanyEntity = company, Supplier = supplier,
                Currency = "CNY", Purpose = "Private file", RequestedById = requester.Id, RequestedByDisplayName = requester.DisplayName
            };
            order.ApprovalTasks.Add(new PurchaseOrderApprovalTask
            {
                StepType = PurchaseOrderApprovalStepType.ProjectManager,
                Sequence = 1,
                AssigneeUserId = manager.Id,
                AssigneeDisplayName = manager.DisplayName,
                Status = PurchaseOrderApprovalTaskStatus.Waiting
            });
            db.PurchaseOrders.Add(order);
            await db.SaveChangesAsync();
            orderId = order.Id;
        }
        await LoginAsAsync(requesterEmail, password);
        var storage = GetService<Aiursoft.EmployeeCenter.Services.FileStorage.StorageService>();
        var logicalPath = $"business-attachments/{requesterId}/{Guid.NewGuid():N}.pdf";
        await using (var stream = new MemoryStream("%PDF-1.4 purchase evidence"u8.ToArray())) await storage.SaveFromStream(logicalPath, stream, isVault: true);
        var upload = await PostForm($"/PurchaseOrders/AddAttachment/{orderId}", new Dictionary<string, string>
        {
            ["storagePath"] = logicalPath, ["category"] = AttachmentCategory.Order.ToString()
        }, tokenUrl: $"/PurchaseOrders/Details/{orderId}");
        Assert.AreEqual(HttpStatusCode.Found, upload.StatusCode);
        var secondUpload = await PostForm($"/PurchaseOrders/AddAttachment/{orderId}", new Dictionary<string, string>
        {
            ["storagePath"] = logicalPath, ["category"] = AttachmentCategory.Order.ToString()
        }, tokenUrl: $"/PurchaseOrders/Details/{orderId}");
        Assert.AreEqual(HttpStatusCode.Found, secondUpload.StatusCode);
        var detailsAfterRepeat = await Http.GetAsync($"/PurchaseOrders/Details/{orderId}");
        Assert.Contains("already attached to this order", await detailsAfterRepeat.Content.ReadAsStringAsync());
        Guid attachmentId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var link = await db.AttachmentLinks.SingleAsync(item => item.OwnerType == AttachmentOwnerType.PurchaseOrder && item.OwnerId == orderId.ToString());
            attachmentId = link.AttachmentId;
            link.OwnerId = orderId.ToString().ToLowerInvariant();
            await db.SaveChangesAsync();
        }
        var ownerDownload = await Http.GetAsync($"/PurchaseOrders/Attachment/{orderId}?attachmentId={attachmentId}&ownerType=PurchaseOrder");
        Assert.AreEqual(HttpStatusCode.Found, ownerDownload.StatusCode);
        var ownerPreview = await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={attachmentId}&ownerType=PurchaseOrder");
        Assert.AreEqual(HttpStatusCode.OK, ownerPreview.StatusCode);
        Assert.AreEqual("application/pdf", ownerPreview.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("inline", ownerPreview.Content.Headers.ContentDisposition?.DispositionType);
        Assert.IsTrue(ownerPreview.Headers.CacheControl?.Private == true && ownerPreview.Headers.CacheControl?.NoStore == true);
        await LoginAsAsync(managerEmail, password);
        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync($"/PurchaseOrders/Attachment/{orderId}?attachmentId={attachmentId}&ownerType=PurchaseOrder")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={attachmentId}&ownerType=PurchaseOrder")).StatusCode);
        await LoginAsAsync(outsiderEmail, password);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/PurchaseOrders/Attachment/{orderId}?attachmentId={attachmentId}&ownerType=PurchaseOrder")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={attachmentId}&ownerType=PurchaseOrder")).StatusCode);
    }

    [TestMethod]
    public async Task ProcurementRoleMemberSeesPendingApprovalAndMultiplePrivateOriginalsWithoutEditRights()
    {
        var (email, password) = await RegisterAndLoginAsync();
        Guid orderId;
        var attachmentIds = new List<Guid>();
        var paths = new List<string>();
        var storage = GetService<Aiursoft.EmployeeCenter.Services.FileStorage.StorageService>();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(user => user.Email == email);
            var admin = await db.Users.SingleAsync(user => user.Email == "admin@default.com");
            var role = new IdentityRole("Procurement review only") { NormalizedName = "PROCUREMENT REVIEW ONLY" };
            db.Roles.Add(role);
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = actor.Id, RoleId = role.Id });
            db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = role.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecuteProcurement });
            var company = new CompanyEntity { CompanyName = "Review buyer", EntityCode = "REVIEW", CanOwnProjects = true };
            var project = new Project { Code = "REVIEW", Name = "Review project", Currency = "CNY", Status = ProjectStatus.Active,
                ManagerId = admin.Id, OwningCompanyEntity = company,
                Customer = new Customer { Code = "REVIEW", LegalName = "Review customer", CompanyEntity = new CompanyEntity { CompanyName = "Customer", EntityCode = "REVIEW-C", CanBeCustomer = true } } };
            project.Members.Add(new ProjectMember { UserId = actor.Id, UserDisplayName = actor.DisplayName, IsActive = true });
            var cost = new CostObject { Code = "REVIEW", Name = "Review project", Kind = CostObjectKind.Project, CompanyEntity = company, Currency = "CNY", Project = project };
            var order = new PurchaseOrder { OrderNo = "PO-REVIEW", BuyerCompanyEntity = company,
                Supplier = new Supplier { Code = "REVIEW", LegalName = "Review supplier", BankAccount = "DO-NOT-EXPOSE-BANK" },
                RequestedById = admin.Id, RequestedByDisplayName = admin.DisplayName, Currency = "CNY", Purpose = "Review originals", TotalAmount = 500m,
                BusinessStatus = PurchaseOrderBusinessStatus.ProcurementReview };
            order.Lines.Add(new PurchaseOrderLine { Sequence = 1, Description = "Hardware", Quantity = 1, UnitPrice = 500m, GrossAmount = 500m,
                Allocations = [new PurchaseOrderAllocation { CostObject = cost, Amount = 500m }] });
            order.ApprovalTasks.Add(new PurchaseOrderApprovalTask { StepType = PurchaseOrderApprovalStepType.Procurement,
                RequiredPermission = AppPermissionNames.CanExecuteProcurement, Sequence = 1, Status = PurchaseOrderApprovalTaskStatus.Pending });
            db.PurchaseOrders.Add(order);
            for (var index = 0; index < 2; index++)
            {
                var path = $"business-attachments/{admin.Id}/{Guid.NewGuid():N}.pdf";
                paths.Add(path);
                await using var stream = new MemoryStream("%PDF-1.4 original"u8.ToArray());
                await storage.SaveFromStream(path, stream, isVault: true);
                var attachment = new Attachment { OriginalFileName = $"signed-{index}.pdf", StoragePath = path, StorageArea = AttachmentStorageArea.Vault,
                    Size = 17, Sha256 = new string('a', 64), UploadedById = admin.Id };
                db.AttachmentLinks.Add(new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseOrder,
                    OwnerId = order.Id.ToString(), Category = AttachmentCategory.Contract });
                attachmentIds.Add(attachment.Id);
            }
            await db.SaveChangesAsync();
            orderId = order.Id;
        }
        try
        {
            await LoginAsAsync(email, password);
            var html = await Http.GetStringAsync($"/PurchaseOrders/Details/{orderId}");
            Assert.Contains("purchase-order-approval-form", html);
            Assert.Contains("signed-0.pdf", html);
            Assert.Contains("signed-1.pdf", html);
            Assert.Contains("500.00", html);
            Assert.DoesNotContain("DO-NOT-EXPOSE-BANK", html);
            Assert.DoesNotContain("purchase-order-attachment-form", html);
            foreach (var id in attachmentIds)
            {
                var preview = await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={id}&ownerType=PurchaseOrder");
                Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
                Assert.AreEqual("application/pdf", preview.Content.Headers.ContentType?.MediaType);
                Assert.IsTrue(preview.Headers.CacheControl?.NoStore == true);
                Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{Guid.NewGuid()}?attachmentId={id}&ownerType=PurchaseOrder")).StatusCode);
            }
            await RegisterAndLoginAsync();
            Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/PurchaseOrders/Details/{orderId}")).StatusCode);
            foreach (var id in attachmentIds)
                Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={id}&ownerType=PurchaseOrder")).StatusCode);
        }
        finally
        {
            foreach (var path in paths) System.IO.File.Delete(storage.GetFilePhysicalPath(path, isVault: true));
        }
    }

    [TestMethod]
    public async Task NormalUserCannotAccessProcurementAdministration()
    {
        await RegisterAndLoginAsync();
        AssertRedirect(await Http.GetAsync("/Suppliers/Index"), "/Error/Code403", exact: false);
        AssertRedirect(await Http.GetAsync("/Payables/Index"), "/Error/Code403", exact: false);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/Assets/Vendors")).StatusCode == HttpStatusCode.Found ? HttpStatusCode.OK : (await Http.GetAsync("/Assets/Vendors")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/Contract/Index")).StatusCode);
    }

    private static readonly byte[] TestJpegBytes = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////2wBDAf//////////////////////////////////////////////////////////////////////////////////////wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAf/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIQAxAAAAH/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAEFAqf/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAEDAQE/Aaf/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAECAQE/Aaf/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAY/Aqf/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/If/EABQRAQAAAAAAAAAAAAAAAAAAABD/2gAIAQEAAT8h/9k=");

    private static User UserFor(string email, string displayName) => new()
    {
        UserName = email.Split('@')[0], Email = email, DisplayName = displayName, AvatarRelativePath = User.DefaultAvatarPath
    };
}
