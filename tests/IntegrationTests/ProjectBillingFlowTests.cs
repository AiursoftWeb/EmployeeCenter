using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.BackgroundJobs;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ProjectBillingFlowTests : TestBase
{
    [TestMethod]
    public async Task SalesContractMoneyUxRendersAndInvariantAmountBindsExactly()
    {
        await LoginAsAdmin();
        var get = await Http.GetAsync("/SalesContracts/Create");
        get.EnsureSuccessStatusCode();
        var html = await get.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "data-money-input");
        StringAssert.Contains(html, "data-money-confirm");
        StringAssert.Contains(html, "data-currency-decimals=\"2\"");
        Assert.AreEqual(1, Regex.Matches(html, "scripts/money-input\\.js").Count);

        int companyId;
        int customerId;
        int projectId;
        string ownerId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var owner = await db.Users.FirstAsync();
            var company = new CompanyEntity
            {
                CompanyName = "Money UX Seller",
                EntityCode = $"MONEY-{Guid.NewGuid():N}",
                CustomerCode = $"CUSTOMER-{Guid.NewGuid():N}",
                CanOwnProjects = true,
                CanBeCustomer = true
            };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Money UX Customer", CompanyEntity = company };
            var project = new Project
            {
                Code = $"MU-{Guid.NewGuid():N}"[..20],
                Name = "Money UX Project",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                Customer = customer,
                OwningCompanyEntity = company,
                ManagerId = owner.Id
            };
            db.Add(project);
            await db.SaveChangesAsync();
            companyId = company.Id;
            customerId = customer.Id;
            projectId = project.Id;
            ownerId = owner.Id;
        }
        var contractNo = $"MONEY-{Guid.NewGuid():N}"[..24].ToUpperInvariant();
        var post = await PostForm("/SalesContracts/Create", new Dictionary<string, string>
        {
            ["ContractNo"] = contractNo,
            ["Name"] = "Money UX Binding",
            ["ProjectId"] = projectId.ToString(),
            ["SellerCompanyEntityId"] = companyId.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["Currency"] = "CNY",
            ["ContractAmount"] = "10000.25",
            ["TaxRate"] = "6",
            ["TaxIncluded"] = "true",
            ["SignedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"),
            ["OwnerId"] = ownerId
        });
        Assert.AreEqual(HttpStatusCode.Found, post.StatusCode);
        using var verifyScope = Server.Services.CreateScope();
        var saved = await verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>()
            .SalesContracts.SingleAsync(item => item.ContractNo == contractNo);
        Assert.AreEqual(10000.25m, saved.ContractAmount);

        var invalid = await PostForm("/SalesContracts/Create", new Dictionary<string, string>
        {
            ["ContractNo"] = $"INVALID-{Guid.NewGuid():N}"[..24],
            ["Name"] = "Invalid Amount",
            ["ProjectId"] = projectId.ToString(),
            ["SellerCompanyEntityId"] = companyId.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["Currency"] = "CNY",
            ["ContractAmount"] = "not-an-amount",
            ["TaxRate"] = "6",
            ["TaxIncluded"] = "true",
            ["SignedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"),
            ["OwnerId"] = ownerId
        });
        Assert.AreEqual(HttpStatusCode.OK, invalid.StatusCode);
        StringAssert.Contains(await invalid.Content.ReadAsStringAsync(), "data-money-input");
    }

    [TestMethod]
    public async Task InvariantMarkerBindsDotDecimalUnderDecimalCommaCulture()
    {
        await LoginAsAdmin();
        var cultureResponse = await Http.GetAsync("/Culture/Set?culture=de-DE&returnUrl=/");
        Assert.AreEqual(HttpStatusCode.Found, cultureResponse.StatusCode);

        int companyId;
        int customerId;
        int projectId;
        string ownerId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var owner = await db.Users.FirstAsync();
            var company = new CompanyEntity { CompanyName = "Invariant Seller", EntityCode = $"INV-{Guid.NewGuid():N}", CustomerCode = $"IC-{Guid.NewGuid():N}", CanOwnProjects = true, CanBeCustomer = true };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Invariant Customer", CompanyEntity = company };
            var project = new Project { Code = $"IV-{Guid.NewGuid():N}"[..20], Name = "Invariant Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = owner.Id };
            db.Add(project);
            await db.SaveChangesAsync();
            companyId = company.Id; customerId = customer.Id; projectId = project.Id; ownerId = owner.Id;
        }
        var contractNo = $"IV-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var response = await PostForm("/SalesContracts/Create", new Dictionary<string, string>
        {
            ["ContractNo"] = contractNo, ["Name"] = "Invariant binding", ["ProjectId"] = projectId.ToString(),
            ["SellerCompanyEntityId"] = companyId.ToString(), ["CustomerId"] = customerId.ToString(), ["Currency"] = "CNY",
            ["ContractAmount"] = "10000.25", ["__Invariant"] = "ContractAmount", ["TaxRate"] = "6",
            ["TaxIncluded"] = "true", ["SignedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["OwnerId"] = ownerId
        });
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        using var verify = Server.Services.CreateScope();
        Assert.AreEqual(10000.25m, (await verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().SalesContracts.SingleAsync(value => value.ContractNo == contractNo)).ContractAmount);
    }

    [TestMethod]
    public async Task RawProjectBudgetAmountBindsInvariantlyUnderFrenchCulture()
    {
        await LoginAsAdmin();
        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync("/Culture/Set?culture=fr-FR&returnUrl=/")).StatusCode);
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var owner = await db.Users.FirstAsync();
            var company = new CompanyEntity { CompanyName = "Budget company", EntityCode = $"BC-{Guid.NewGuid():N}", CustomerCode = $"BCC-{Guid.NewGuid():N}", CanOwnProjects = true, CanBeCustomer = true };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Budget customer", CompanyEntity = company };
            var project = new Project { Code = $"BP-{Guid.NewGuid():N}"[..20], Name = "Budget invariant", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = owner.Id, Currency = "CNY" };
            db.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }
        var response = await PostForm($"/ProjectFinance/ActivateBudget/{projectId}", new Dictionary<string, string>
        {
            ["Amount"] = "10000.25", ["__Invariant"] = "Amount", ["EffectiveFrom"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["Reason"] = "Invariant binding"
        }, tokenUrl: $"/ProjectFinance/Index/{projectId}");
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        using var verify = Server.Services.CreateScope();
        Assert.AreEqual(10000.25m, (await verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ProjectBudgets.SingleAsync(value => value.ProjectId == projectId)).Amount);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "Project billing issues a matching OCR batch and opens receivables")]
    [DataRow(false, DisplayName = "Project billing sends a batch short by one cent to review without issuing")]
    public async Task ProjectContractApplicationInvoiceAndReceivableFlowWorks(bool exactBatchTotal)
    {
        var applicantEmail = $"billing-applicant-{Guid.NewGuid():N}@aiursoft.com";
        var managerEmail = $"billing-manager-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        const string sellerTaxId = "000000000000000001";
        const string buyerTaxId = "000000000000000002";
        var issueDate = DateTime.UtcNow.Date;
        var dueDate = issueDate.AddDays(35);
        string applicantId;
        string managerId;
        int projectId;
        int companyId;
        int customerId;

        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var applicant = new User { UserName = applicantEmail.Split('@')[0], Email = applicantEmail, DisplayName = "Billing Applicant", AvatarRelativePath = User.DefaultAvatarPath };
            var manager = new User { UserName = managerEmail.Split('@')[0], Email = managerEmail, DisplayName = "Billing Manager", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await userManager.CreateAsync(applicant, password)).Succeeded);
            Assert.IsTrue((await userManager.CreateAsync(manager, password)).Succeeded);
            applicantId = applicant.Id;
            managerId = manager.Id;

            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = applicant.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanSubmitInvoiceApplications
            });
            var company = new CompanyEntity { CompanyName = "Billing Flow Seller", EntityCode = sellerTaxId, CustomerCode = $"CUSTOMER-{Guid.NewGuid():N}", CanOwnProjects = true, CanBeCustomer = true };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Billing Flow Customer", TaxIdentifier = buyerTaxId, CompanyEntity = company };
            var project = new Project
            {
                Code = $"PRJ-{Guid.NewGuid():N}"[..20],
                Name = "Billing Flow Project",
                Type = ProjectType.SoftwareDevelopment,
                Status = ProjectStatus.Active,
                Customer = customer,
                OwningCompanyEntity = company,
                ManagerId = manager.Id
            };
            project.Members.Add(new ProjectMember { UserId = applicant.Id, UserDisplayName = applicant.DisplayName, Role = ProjectMemberRole.Member });
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
            companyId = company.Id;
            customerId = customer.Id;
        }

        await LoginAsAdmin();
        var contractNumber = $"SC-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var createContract = await PostForm("/SalesContracts/Create", new Dictionary<string, string>
        {
            ["ContractNo"] = contractNumber,
            ["Name"] = "Billing Flow Contract",
            ["ProjectId"] = projectId.ToString(),
            ["SellerCompanyEntityId"] = companyId.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["Currency"] = "CNY",
            ["ContractAmount"] = "1000",
            ["TaxRate"] = "10",
            ["TaxIncluded"] = "true",
            ["InvoiceTitle"] = "Software service",
            ["SignedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"),
            ["OwnerId"] = managerId
        });
        Assert.AreEqual(HttpStatusCode.Found, createContract.StatusCode);

        Guid contractId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.SalesContracts.SingleAsync(item => item.ContractNo == contractNumber);
            contractId = contract.Id;
            Assert.AreEqual(0.1m, contract.TaxRate);
        }
        var contractDetails = await Http.GetAsync($"/SalesContracts/Details/{contractId}");
        contractDetails.EnsureSuccessStatusCode();
        StringAssert.Contains(await contractDetails.Content.ReadAsStringAsync(), "10.00%");
        var addPlan = await PostForm($"/SalesContracts/AddPlan/{contractId}", new Dictionary<string, string>
        {
            ["StageName"] = "Acceptance",
            ["PlannedAmount"] = "1000",
            ["PlannedInvoiceDate"] = issueDate.AddDays(5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["ExpectedReceiptDate"] = dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        }, tokenUrl: $"/SalesContracts/Details/{contractId}");
        Assert.AreEqual(HttpStatusCode.Found, addPlan.StatusCode);

        long contractVersion;
        long planId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            contractVersion = await db.SalesContracts.Where(contract => contract.Id == contractId).Select(contract => contract.Version).SingleAsync();
            planId = await db.InvoicePlans.Where(plan => plan.SalesContractId == contractId).Select(plan => plan.Id).SingleAsync();
        }
        var activate = await PostForm($"/SalesContracts/Activate/{contractId}", new Dictionary<string, string> { ["version"] = contractVersion.ToString() }, tokenUrl: $"/SalesContracts/Details/{contractId}");
        Assert.AreEqual(HttpStatusCode.Found, activate.StatusCode);

        await LoginAsAsync(applicantEmail, password);
        var createApplication = await PostForm("/Billing/CreateApplication", new Dictionary<string, string>
        {
            ["SalesContractId"] = contractId.ToString(),
            ["InvoicePlanId"] = planId.ToString(),
            ["RequestedAmount"] = "600",
            ["RequestedInvoiceDate"] = DateTime.UtcNow.Date.AddDays(5).ToString("yyyy-MM-dd"),
            ["Reason"] = "Acceptance milestone"
        });
        Assert.AreEqual(HttpStatusCode.Found, createApplication.StatusCode);

        Guid applicationId;
        long applicationVersion;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var application = await db.InvoiceApplications.SingleAsync(item => item.ApplicantId == applicantId && item.SalesContractId == contractId);
            applicationId = application.Id;
            applicationVersion = application.Version;
        }
        var submit = await PostForm($"/Billing/SubmitApplication/{applicationId}", new Dictionary<string, string> { ["version"] = applicationVersion.ToString() }, tokenUrl: $"/Billing/ApplicationDetails/{applicationId}");
        Assert.AreEqual(HttpStatusCode.Found, submit.StatusCode);

        long managerTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            managerTaskId = (await db.InvoiceApprovalTasks.SingleAsync(task => task.InvoiceApplicationId == applicationId && task.StepType == InvoiceApprovalStepType.ProjectManager)).Id;
        }
        await LoginAsAsync(managerEmail, password);
        var managerApprove = await PostForm("/Billing/Act", new Dictionary<string, string>
        {
            ["TaskId"] = managerTaskId.ToString(),
            ["Action"] = InvoiceApprovalTaskStatus.Approved.ToString(),
            ["Comment"] = "Project milestone confirmed"
        }, tokenUrl: $"/Billing/ApplicationDetails/{applicationId}");
        Assert.AreEqual(HttpStatusCode.Found, managerApprove.StatusCode);

        await LoginAsAdmin();
        long financeTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            financeTaskId = (await db.InvoiceApprovalTasks.SingleAsync(task => task.InvoiceApplicationId == applicationId && task.StepType == InvoiceApprovalStepType.Finance)).Id;
        }
        var financeApprove = await PostForm("/Billing/Act", new Dictionary<string, string>
        {
            ["TaskId"] = financeTaskId.ToString(),
            ["Action"] = InvoiceApprovalTaskStatus.Approved.ToString(),
            ["Comment"] = "Finance approved"
        }, tokenUrl: $"/Billing/ApplicationDetails/{applicationId}");
        Assert.AreEqual(HttpStatusCode.Found, financeApprove.StatusCode);

        var detailsUrl = $"/Billing/ApplicationDetails/{applicationId}";
        var issueHtml = await Http.GetStringAsync(detailsUrl);
        var issuedInvoiceForm = Regex.Match(issueHtml, "<form(?=[^>]*id=\"queue-issued-sales-invoice-form\").*?</form>", RegexOptions.Singleline).Value;
        StringAssert.Contains(issuedInvoiceForm, "action=\"/Billing/QueueIssuedSalesInvoice\"");
        StringAssert.Contains(issuedInvoiceForm, "accept=\".pdf,.ofd,application/pdf\"");
        StringAssert.Contains(issueHtml, "Issued invoice recognition");
        Assert.DoesNotContain("name=\"GrossAmount\"", issueHtml);
        Assert.DoesNotContain("name=\"InvoiceNo\"", issueHtml);

        var uploadGrant = Regex.Match(issueHtml, "fetch\\((\"[^\"]+\"), \\{ method: 'POST', body \\}\\)");
        Assert.IsTrue(uploadGrant.Success, "The issuance page must offer a private upload grant.");
        var uploadUrl = JsonSerializer.Deserialize<string>(uploadGrant.Groups[1].Value)!;
        Assert.StartsWith("/upload-private/business-attachments/", uploadUrl);
        var invoiceNumberPrefix = $"TEST{Guid.NewGuid():N}".ToUpperInvariant();
        var originals = new[]
        {
            (Number: $"{invoiceNumberPrefix}1", FileName: "issued-1.ofd", Net: 245.45m, Tax: 24.55m, Gross: 270m),
            (Number: $"{invoiceNumberPrefix}2", FileName: "issued-2.ofd", Net: exactBatchTotal ? 300m : 299.99m, Tax: 30m, Gross: exactBatchTotal ? 330m : 329.99m)
        };
        var queueFields = new Dictionary<string, string> { ["ApplicationId"] = applicationId.ToString() };
        for (var index = 0; index < originals.Length; index++)
        {
            var original = originals[index];
            var text = FormattableString.Invariant($"""
                电子普通发票
                发票号码：{original.Number}
                开票日期：{issueDate:yyyy-MM-dd}
                销售方纳税人识别号：{sellerTaxId}
                购买方纳税人识别号：{buyerTaxId}
                不含税金额：{original.Net:F2}
                税额：{original.Tax:F2}
                税率：10%
                价税合计（小写）￥{original.Gross:F2}
                币种：CNY
                """);
            queueFields[$"Files[{index}].StoragePath"] = await UploadIssuedOfdAsync(uploadUrl, original.FileName, text);
            queueFields[$"Files[{index}].OriginalFileName"] = original.FileName;
        }

        const string queueUrl = "/Billing/QueueIssuedSalesInvoice";
        await LoginAsAsync(applicantEmail, password);
        Assert.DoesNotContain("id=\"queue-issued-sales-invoice-form\"", await Http.GetStringAsync(detailsUrl));
        using var denied = await PostForm(queueUrl, new Dictionary<string, string>(queueFields), tokenUrl: "/Billing/CreateApplication");
        AssertRedirect(denied, "/Error/Code403", exact: false);
        await LoginAsAdmin();
        using var queued = await PostForm(queueUrl, queueFields, detailsUrl);
        Assert.AreEqual(HttpStatusCode.Found, queued.StatusCode, await queued.Content.ReadAsStringAsync());
        AssertRedirect(queued, detailsUrl);

        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var batch = await db.SalesInvoiceIssuanceBatches.Include(item => item.Documents)
                .SingleAsync(item => item.InvoiceApplicationId == applicationId);
            Assert.AreEqual(SalesInvoiceIssuanceBatchStatus.Recognizing, batch.Status);
            Assert.AreEqual(600m, batch.ExpectedGrossAmount);
            Assert.AreEqual(originals.Length, batch.Documents.Count);
            Assert.IsTrue(batch.Documents.All(document => document.ProcessingStatus == InvoiceDocumentProcessingStatus.Queued));
            Assert.IsFalse(await db.SalesInvoices.AnyAsync(invoice => invoice.InvoiceApplicationId == applicationId));
            Assert.IsFalse(await db.Receivables.AnyAsync(receivable => receivable.ProjectId == projectId));
        }
        Assert.DoesNotContain("id=\"queue-issued-sales-invoice-form\"", await Http.GetStringAsync(detailsUrl));

        using (var scope = Server.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DocumentProcessingJobRunner>().ExecuteAsync();
        }

        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var batch = await db.SalesInvoiceIssuanceBatches.Include(item => item.Documents).ThenInclude(document => document.PrimaryAttachment)
                .SingleAsync(item => item.InvoiceApplicationId == applicationId);
            var application = await db.InvoiceApplications.SingleAsync(item => item.Id == applicationId);
            Assert.AreEqual(originals.Sum(original => original.Gross), batch.RecognizedGrossAmount, batch.FailureReason);
            Assert.IsNull(application.IssuedInvoiceAcknowledgedAt);
            foreach (var original in originals)
            {
                var document = batch.Documents.Single(item => item.PrimaryAttachment!.OriginalFileName == original.FileName);
                Assert.AreEqual(InvoiceDocumentProcessingStatus.Confirmed, document.ProcessingStatus);
                Assert.AreEqual(InvoiceVerificationStatus.MachineConfirmed, document.VerificationStatus);
                Assert.AreEqual(original.Number, document.InvoiceNumber);
                Assert.AreEqual(original.Gross, document.GrossAmount);
            }

            if (!exactBatchTotal)
            {
                Assert.AreEqual(SalesInvoiceIssuanceBatchStatus.NeedsReview, batch.Status);
                Assert.AreEqual("IssuedInvoiceBatchAmountDoesNotExactlyMatchApplication", batch.FailureReason);
                Assert.AreEqual(InvoiceApplicationBusinessStatus.Approved, application.BusinessStatus);
                Assert.IsFalse(await db.SalesInvoices.AnyAsync(invoice => invoice.InvoiceApplicationId == applicationId));
                Assert.IsFalse(await db.Receivables.AnyAsync(receivable => receivable.ProjectId == projectId));
                return;
            }

            Assert.AreEqual(SalesInvoiceIssuanceBatchStatus.Issued, batch.Status);
            Assert.AreEqual(InvoiceApplicationBusinessStatus.Issued, application.BusinessStatus);
            var invoices = await db.SalesInvoices.Include(invoice => invoice.Receivable)
                .Where(invoice => invoice.InvoiceApplicationId == applicationId).ToListAsync();
            Assert.AreEqual(originals.Length, invoices.Count);
            foreach (var original in originals)
            {
                var invoice = invoices.Single(item => item.InvoiceNo == original.Number);
                var document = batch.Documents.Single(item => item.InvoiceNumber == original.Number);
                Assert.AreEqual(contractId, invoice.SalesContractId);
                Assert.AreEqual(document.Id, invoice.IssuedInvoiceDocumentId);
                Assert.AreEqual(document.PrimaryAttachmentId, invoice.IssuedInvoiceAttachmentId);
                Assert.AreEqual(issueDate, invoice.InvoiceDate);
                Assert.AreEqual("CNY", invoice.Currency);
                Assert.AreEqual(original.Net, invoice.NetAmount);
                Assert.AreEqual(original.Tax, invoice.TaxAmount);
                Assert.AreEqual(original.Gross, invoice.GrossAmount);
                Assert.IsNotNull(invoice.Receivable);
                Assert.AreEqual(projectId, invoice.Receivable.ProjectId);
                Assert.AreEqual(customerId, invoice.Receivable.CustomerId);
                Assert.AreEqual("CNY", invoice.Receivable.Currency);
                Assert.AreEqual(original.Gross, invoice.Receivable.OriginalAmount);
                Assert.AreEqual(dueDate, invoice.Receivable.DueDate);
                Assert.AreEqual(ReceivableStatus.Open, invoice.Receivable.Status);
            }
        }

        var receivablesHtml = await Http.GetStringAsync("/Billing/Receivables");
        foreach (var original in originals)
            StringAssert.Contains(receivablesHtml, original.Number);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/Invoice/Index")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/ManageContract/Index")).StatusCode);

        await LoginAsAsync(applicantEmail, password);
        var acknowledgeUrl = $"/Billing/AcknowledgeIssuedInvoice/{applicationId}";
        StringAssert.Contains(await Http.GetStringAsync(detailsUrl), acknowledgeUrl);
        using var acknowledge = await PostForm(acknowledgeUrl, new Dictionary<string, string>(), detailsUrl);
        AssertRedirect(acknowledge, detailsUrl);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var application = await db.InvoiceApplications.SingleAsync(item => item.Id == applicationId);
            Assert.AreEqual(InvoiceApplicationBusinessStatus.Issued, application.BusinessStatus);
            Assert.AreEqual(applicantId, application.IssuedInvoiceAcknowledgedById);
            Assert.IsNotNull(application.IssuedInvoiceAcknowledgedAt);
            Assert.AreEqual(originals.Length, await db.Receivables.CountAsync(item => item.ProjectId == projectId));
        }
    }

    private async Task<string> UploadIssuedOfdAsync(string uploadUrl, string fileName, string invoiceText)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var manifest = archive.CreateEntry("OFD.xml").Open())
                new XElement("OFD").Save(manifest);
            using var page = archive.CreateEntry("Doc_0/Pages/Page_0/Content.xml").Open();
            new XElement("Page", invoiceText.Split('\n').Select(line => new XElement("TextObject", new XElement("TextCode", line)))).Save(page);
        }
        using var body = new MultipartFormDataContent();
        using var file = new ByteArrayContent(stream.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/ofd");
        body.Add(file, "file", fileName);
        using var response = await Http.PostAsync(uploadUrl, body);
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, responseBody);
        using var result = JsonDocument.Parse(responseBody);
        return result.RootElement.GetProperty("Path").GetString()!;
    }

    [TestMethod]
    public async Task InvoicePlanNodeCorrectionUxAndServerProtectionWork()
    {
        await LoginAsAdmin();
        Guid contractId;
        long duplicatePlanId;
        long referencedPlanId;
        int node1Id;
        int node2Id;
        int node3Id;
        int crossProjectNodeId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Node UX Seller", EntityCode = $"NODE-{Guid.NewGuid():N}", CustomerCode = $"NC-{Guid.NewGuid():N}", CanOwnProjects = true, CanBeCustomer = true };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Node UX Customer", CompanyEntity = company };
            var project = new Project { Code = $"NP-{Guid.NewGuid():N}"[..20], Name = "AnduinOS 2.0开发", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var node1 = new ProjectNode { Project = project, Sequence = 1, Name = "合同签订" };
            var node2 = new ProjectNode { Project = project, Sequence = 2, Name = "设计" };
            var node3 = new ProjectNode { Project = project, Sequence = 3, Name = "框架开发及验收" };
            var contract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..20], Name = "Node correction", Project = project, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100000m, Status = SalesContractStatus.Draft };
            var first = new InvoicePlan { SalesContract = contract, Sequence = 1, StageName = "合同签订", ProjectNode = node1, PlannedAmount = 10000m, PlannedInvoiceDate = DateTime.UtcNow.Date };
            var duplicate = new InvoicePlan { SalesContract = contract, Sequence = 2, StageName = "设计完成", ProjectNode = node1, PlannedAmount = 30000m, PlannedInvoiceDate = DateTime.UtcNow.Date };
            var referenced = new InvoicePlan { SalesContract = contract, Sequence = 3, StageName = "框架开发及验收", ProjectNode = node3, PlannedAmount = 10000m, PlannedInvoiceDate = DateTime.UtcNow.Date };
            var application = new InvoiceApplication { ApplicationNo = $"IA-{Guid.NewGuid():N}"[..20], SalesContract = contract, InvoicePlan = referenced, ApplicantId = admin.Id, ApplicantDisplayName = admin.DisplayName, RequestedAmount = 10m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date };
            var otherProject = new Project { Code = $"OP-{Guid.NewGuid():N}"[..20], Name = "Other", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var crossNode = new ProjectNode { Project = otherProject, Sequence = 1, Name = "Other" };
            db.AddRange(first, duplicate, application, node2, crossNode);
            await db.SaveChangesAsync();
            contractId = contract.Id;
            duplicatePlanId = duplicate.Id;
            referencedPlanId = referenced.Id;
            node1Id = node1.Id;
            node2Id = node2.Id;
            node3Id = node3.Id;
            crossProjectNodeId = crossNode.Id;
        }

        var details = await Http.GetAsync($"/SalesContracts/Details/{contractId}");
        details.EnsureSuccessStatusCode();
        var detailsHtml = await details.Content.ReadAsStringAsync();
        StringAssert.Contains(detailsHtml, "Project Node");
        StringAssert.Contains(detailsHtml, "&#x5408;&#x540C;&#x7B7E;&#x8BA2;");
        StringAssert.Contains(detailsHtml, "Duplicate link");
        StringAssert.Contains(detailsHtml, "Invoice Plan Coverage");
        StringAssert.Contains(detailsHtml, "Planned Total");
        StringAssert.Contains(detailsHtml, "Unplanned Amount");
        StringAssert.Contains(detailsHtml, "Coverage");
        StringAssert.Contains(detailsHtml, "Complete 100% coverage before activating the contract.");
        StringAssert.Contains(detailsHtml, "disabled=\"disabled\"");
        StringAssert.Contains(detailsHtml, "&#x8BBE;&#x8BA1;");
        Assert.IsTrue(Regex.Matches(detailsHtml, $"<option value=\"{node2Id}\"").Count >= 1);
        Assert.IsTrue(Regex.Matches(detailsHtml, $"<option value=\"{node1Id}\"").Count < Regex.Matches(detailsHtml, $"<option value=\"{node2Id}\"").Count);
        Assert.IsTrue(Regex.Matches(detailsHtml, $"<option value=\"{node3Id}\"").Count < Regex.Matches(detailsHtml, $"<option value=\"{node2Id}\"").Count);
        StringAssert.Contains(detailsHtml, "-- Select Project Node --");
        Assert.DoesNotContain(">No node<", detailsHtml);
        StringAssert.Contains(detailsHtml, "Referenced invoice plans cannot be edited.");
        StringAssert.Contains(detailsHtml, "An invoice application references this plan, so it cannot be deleted.");

        var edit = await Http.GetAsync($"/SalesContracts/EditPlan/{contractId}?planId={duplicatePlanId}");
        edit.EnsureSuccessStatusCode();
        var editHtml = await edit.Content.ReadAsStringAsync();
        StringAssert.Contains(editHtml, "#2 &#x8BBE;&#x8BA1;");
        StringAssert.Contains(editHtml, "duplicated, inactive, or outside the project");
        Assert.AreEqual(0, Regex.Matches(editHtml, $"<option value=\"{node1Id}\"").Count);

        long duplicateVersion;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            duplicateVersion = await db.InvoicePlans.Where(plan => plan.Id == duplicatePlanId).Select(plan => plan.Version).SingleAsync();
        }
        var craftedDuplicate = await PostForm("/SalesContracts/EditPlan", PlanEditForm(contractId, duplicatePlanId, duplicateVersion, node1Id), tokenUrl: $"/SalesContracts/EditPlan/{contractId}?planId={duplicatePlanId}");
        Assert.AreEqual(HttpStatusCode.OK, craftedDuplicate.StatusCode);
        StringAssert.Contains(await craftedDuplicate.Content.ReadAsStringAsync(), "already linked to another invoice plan");
        var craftedCrossProject = await PostForm("/SalesContracts/EditPlan", PlanEditForm(contractId, duplicatePlanId, duplicateVersion, crossProjectNodeId), tokenUrl: $"/SalesContracts/EditPlan/{contractId}?planId={duplicatePlanId}");
        Assert.AreEqual(HttpStatusCode.OK, craftedCrossProject.StatusCode);
        StringAssert.Contains(await craftedCrossProject.Content.ReadAsStringAsync(), "from this contract&#x27;s project");

        var repair = await PostForm("/SalesContracts/EditPlan", PlanEditForm(contractId, duplicatePlanId, duplicateVersion, node2Id), tokenUrl: $"/SalesContracts/EditPlan/{contractId}?planId={duplicatePlanId}");
        Assert.AreEqual(HttpStatusCode.Found, repair.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(node2Id, (await db.InvoicePlans.FindAsync(duplicatePlanId))?.ProjectNodeId);
            Assert.IsNotNull(await db.InvoicePlans.FindAsync(referencedPlanId));
        }
    }

    [TestMethod]
    public async Task ContractDetailsUsesBusinessOrderAndContinuousDisplayNumbersWithoutChangingSequence()
    {
        await LoginAsAdmin();
        Guid contractId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Ordered Seller", EntityCode = $"ORD-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"ORD-{Guid.NewGuid():N}", LegalName = "Ordered Customer" };
            var project = new Project { Code = $"OR-{Guid.NewGuid():N}"[..20], Name = "Ordered Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var node1 = new ProjectNode { Project = project, Sequence = 1, Name = "合同签订" };
            var node2 = new ProjectNode { Project = project, Sequence = 2, Name = "设计" };
            var node3 = new ProjectNode { Project = project, Sequence = 3, Name = "框架开发及验收" };
            var contract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..20], Name = "Ordered Contract", Project = project, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m, Status = SalesContractStatus.Draft };
            db.AddRange(
                new InvoicePlan { SalesContract = contract, Sequence = 3, StageName = "合同签订", ProjectNode = node1, PlannedAmount = 20m, PlannedInvoiceDate = DateTime.UtcNow.Date.AddDays(20) },
                new InvoicePlan { SalesContract = contract, Sequence = 2, StageName = "设计完成", ProjectNode = node2, PlannedAmount = 30m, PlannedInvoiceDate = DateTime.UtcNow.Date.AddDays(10) },
                new InvoicePlan { SalesContract = contract, Sequence = 4, StageName = "框架开发及验收", ProjectNode = node3, PlannedAmount = 50m, PlannedInvoiceDate = DateTime.UtcNow.Date });
            await db.SaveChangesAsync();
            contractId = contract.Id;
        }

        var response = await Http.GetAsync($"/SalesContracts/Details/{contractId}");
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var signing = html.IndexOf("&#x5408;&#x540C;&#x7B7E;&#x8BA2;", StringComparison.Ordinal);
        var design = html.IndexOf("&#x8BBE;&#x8BA1;&#x5B8C;&#x6210;", StringComparison.Ordinal);
        var acceptance = html.IndexOf("&#x6846;&#x67B6;&#x5F00;&#x53D1;&#x53CA;&#x9A8C;&#x6536;", StringComparison.Ordinal);
        Assert.IsTrue(signing >= 0 && signing < design && design < acceptance);
        StringAssert.Matches(html, new Regex(@"<td>1</td>\s*<td>&#x5408;&#x540C;&#x7B7E;&#x8BA2;</td>"));
        StringAssert.Matches(html, new Regex(@"<td>2</td>\s*<td>&#x8BBE;&#x8BA1;&#x5B8C;&#x6210;</td>"));
        StringAssert.Matches(html, new Regex(@"<td>3</td>\s*<td>&#x6846;&#x67B6;&#x5F00;&#x53D1;&#x53CA;&#x9A8C;&#x6536;</td>"));

        using var verify = Server.Services.CreateScope();
        CollectionAssert.AreEquivalent(new[] { 2, 3, 4 }, await verify.ServiceProvider
            .GetRequiredService<EmployeeCenterDbContext>().InvoicePlans
            .Where(plan => plan.SalesContractId == contractId).Select(plan => plan.Sequence).ToArrayAsync());
    }

    [TestMethod]
    public async Task InvoiceApplicationPlanPickerIsContractScopedAndRetainsHistoricalCurrentPlan()
    {
        var applicantEmail = $"plan-picker-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        Guid firstContractId;
        Guid secondContractId;
        long firstPlanId;
        long secondPlanId;
        long inaccessiblePlanId;
        Guid applicationId;
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var applicant = new User { UserName = applicantEmail.Split('@')[0], Email = applicantEmail, DisplayName = "Plan Picker", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await userManager.CreateAsync(applicant, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = applicant.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanSubmitInvoiceApplications });
            var company = new CompanyEntity { CompanyName = "Picker Seller", EntityCode = $"PICK-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"PICK-{Guid.NewGuid():N}", LegalName = "Picker Customer" };
            var firstProject = new Project { Code = $"P1-{Guid.NewGuid():N}"[..20], Name = "Picker Project 1", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = applicant.Id };
            var secondProject = new Project { Code = $"P2-{Guid.NewGuid():N}"[..20], Name = "Picker Project 2", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = applicant.Id };
            var hiddenProject = new Project { Code = $"PH-{Guid.NewGuid():N}"[..20], Name = "Hidden Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company };
            var firstNode = new ProjectNode { Project = firstProject, Sequence = 1, Name = "First node" };
            var secondNode = new ProjectNode { Project = secondProject, Sequence = 1, Name = "Second node" };
            var firstContract = new SalesContract { ContractNo = "AA-PICKER", Name = "First accessible", Project = firstProject, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m, Status = SalesContractStatus.Active };
            var secondContract = new SalesContract { ContractNo = "BB-PICKER", Name = "Second accessible", Project = secondProject, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m, Status = SalesContractStatus.Active };
            var hiddenContract = new SalesContract { ContractNo = "ZZ-HIDDEN", Name = "Inaccessible", Project = hiddenProject, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m, Status = SalesContractStatus.Active };
            var firstPlan = new InvoicePlan { SalesContract = firstContract, Sequence = 3, StageName = "First plan", ProjectNode = firstNode, PlannedAmount = 100m, PlannedInvoiceDate = DateTime.UtcNow.Date, Status = InvoicePlanStatus.Ready };
            var secondPlan = new InvoicePlan { SalesContract = secondContract, Sequence = 2, StageName = "Second plan", ProjectNode = secondNode, PlannedAmount = 100m, PlannedInvoiceDate = DateTime.UtcNow.Date, Status = InvoicePlanStatus.Ready };
            var hiddenPlan = new InvoicePlan { SalesContract = hiddenContract, Sequence = 1, StageName = "Secret plan", PlannedAmount = 100m, PlannedInvoiceDate = DateTime.UtcNow.Date, Status = InvoicePlanStatus.Ready };
            var application = new InvoiceApplication { ApplicationNo = $"IA-{Guid.NewGuid():N}"[..20], SalesContract = firstContract, InvoicePlan = firstPlan, ApplicantId = applicant.Id, Applicant = applicant, ApplicantDisplayName = applicant.DisplayName, RequestedAmount = 10m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date };
            db.AddRange(firstPlan, secondPlan, hiddenPlan, application);
            await db.SaveChangesAsync();
            firstContractId = firstContract.Id; secondContractId = secondContract.Id;
            firstPlanId = firstPlan.Id; secondPlanId = secondPlan.Id; inaccessiblePlanId = hiddenPlan.Id; applicationId = application.Id;
        }

        await LoginAsAsync(applicantEmail, password);
        var defaultResponse = await Http.GetAsync("/Billing/CreateApplication");
        defaultResponse.EnsureSuccessStatusCode();
        var defaultHtml = await defaultResponse.Content.ReadAsStringAsync();
        StringAssert.Matches(defaultHtml, new Regex($"<option value=\"{firstContractId}\"[^>]* selected=\"selected\""));
        StringAssert.Contains(defaultHtml, $"<option value=\"{firstPlanId}\"");
        Assert.IsFalse(Regex.IsMatch(defaultHtml, $"<select[^>]+id=\"InvoicePlanId\"[\\s\\S]*?<option value=\"{secondPlanId}\"[\\s\\S]*?</select>"));
        StringAssert.Contains(defaultHtml, $"\"planId\":{secondPlanId}");
        Assert.DoesNotContain($"\"planId\":{inaccessiblePlanId}", defaultHtml);
        Assert.DoesNotContain($"<option value=\"{inaccessiblePlanId}\"", defaultHtml);
        StringAssert.Contains(defaultHtml, "invoice-plan-select.js");

        var selectedResponse = await Http.GetAsync($"/Billing/CreateApplication?contractId={secondContractId}");
        selectedResponse.EnsureSuccessStatusCode();
        var selectedHtml = await selectedResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(selectedHtml, $"<option value=\"{secondPlanId}\"");
        Assert.IsFalse(Regex.IsMatch(selectedHtml, $"<select[^>]+id=\"InvoicePlanId\"[\\s\\S]*?<option value=\"{firstPlanId}\"[\\s\\S]*?</select>"));

        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var firstPlan = await db.InvoicePlans.FindAsync(firstPlanId);
            firstPlan!.Status = InvoicePlanStatus.Cancelled;
            await db.SaveChangesAsync();
        }
        var editResponse = await Http.GetAsync($"/Billing/EditApplication/{applicationId}");
        editResponse.EnsureSuccessStatusCode();
        var editHtml = await editResponse.Content.ReadAsStringAsync();
        StringAssert.Matches(editHtml, new Regex($"<option value=\"{firstPlanId}\"[^>]* selected=\"selected\""));
        StringAssert.Contains(editHtml, "current historical plan");

        var crafted = await PostForm("/Billing/CreateApplication", new Dictionary<string, string>
        {
            ["SalesContractId"] = firstContractId.ToString(), ["InvoicePlanId"] = secondPlanId.ToString(),
            ["RequestedAmount"] = "10", ["RequestedInvoiceDate"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd")
        });
        Assert.AreEqual(HttpStatusCode.OK, crafted.StatusCode);
        StringAssert.Contains(await crafted.Content.ReadAsStringAsync(), "Select an active invoice plan from this contract.");
    }

    [TestMethod]
    public async Task InvoicePlanActionsRequireManagePermissionAndDeleteHonorsReferences()
    {
        await LoginAsAdmin();
        Guid contractId;
        long freePlanId;
        long freeVersion;
        long referencedPlanId;
        long referencedVersion;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Delete Seller", EntityCode = $"DEL-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"DEL-{Guid.NewGuid():N}", LegalName = "Delete Customer" };
            var project = new Project { Code = $"DP-{Guid.NewGuid():N}"[..20], Name = "Delete Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var contract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..20], Name = "Delete", Project = project, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m };
            var free = new InvoicePlan { SalesContract = contract, Sequence = 1, StageName = "Free", PlannedAmount = 40m, PlannedInvoiceDate = DateTime.UtcNow.Date };
            var referenced = new InvoicePlan { SalesContract = contract, Sequence = 2, StageName = "Referenced", PlannedAmount = 60m, PlannedInvoiceDate = DateTime.UtcNow.Date };
            var application = new InvoiceApplication { ApplicationNo = $"DI-{Guid.NewGuid():N}"[..20], SalesContract = contract, InvoicePlan = referenced, ApplicantId = admin.Id, ApplicantDisplayName = admin.DisplayName, RequestedAmount = 10m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date };
            db.AddRange(free, application);
            await db.SaveChangesAsync();
            contractId = contract.Id; freePlanId = free.Id; freeVersion = free.Version;
            referencedPlanId = referenced.Id; referencedVersion = referenced.Version;
        }

        var blocked = await PostForm($"/SalesContracts/DeletePlan/{contractId}", new Dictionary<string, string> { ["planId"] = referencedPlanId.ToString(), ["version"] = referencedVersion.ToString() }, tokenUrl: $"/SalesContracts/Details/{contractId}");
        Assert.AreEqual(HttpStatusCode.Found, blocked.StatusCode);
        var blockedDetails = await Http.GetAsync($"/SalesContracts/Details/{contractId}");
        StringAssert.Contains(await blockedDetails.Content.ReadAsStringAsync(), "referenced by an invoice application");
        var deleted = await PostForm($"/SalesContracts/DeletePlan/{contractId}", new Dictionary<string, string> { ["planId"] = freePlanId.ToString(), ["version"] = freeVersion.ToString() }, tokenUrl: $"/SalesContracts/Details/{contractId}");
        Assert.AreEqual(HttpStatusCode.Found, deleted.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.IsNull(await db.InvoicePlans.FindAsync(freePlanId));
            Assert.AreEqual(2, (await db.InvoicePlans.FindAsync(referencedPlanId))?.Sequence);
        }

        await RegisterAndLoginAsync();
        var forbiddenEdit = await Http.GetAsync($"/SalesContracts/EditPlan/{contractId}?planId={referencedPlanId}");
        Assert.AreEqual(HttpStatusCode.Found, forbiddenEdit.StatusCode);
        StringAssert.Contains(forbiddenEdit.Headers.Location?.OriginalString ?? string.Empty, "Code403");
        var forbiddenDelete = await PostForm($"/SalesContracts/DeletePlan/{contractId}", new Dictionary<string, string> { ["planId"] = referencedPlanId.ToString(), ["version"] = referencedVersion.ToString() }, includeToken: false);
        Assert.AreEqual(HttpStatusCode.Found, forbiddenDelete.StatusCode);
        StringAssert.Contains(forbiddenDelete.Headers.Location?.OriginalString ?? string.Empty, "Code403");
    }

    private static Dictionary<string, string> PlanEditForm(Guid contractId, long planId, long version, int nodeId) => new()
    {
        ["ContractId"] = contractId.ToString(), ["PlanId"] = planId.ToString(), ["Version"] = version.ToString(),
        ["StageName"] = "设计完成", ["ProjectNodeId"] = nodeId.ToString(), ["PlannedAmount"] = "30000",
        ["PlannedInvoiceDate"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"),
        ["ExpectedReceiptDate"] = DateTime.UtcNow.Date.AddDays(30).ToString("yyyy-MM-dd"),
        ["TriggerDescription"] = "Design accepted"
    };

    [TestMethod]
    public async Task FinanceAndIssuerCannotReadDraftInvoiceApplication()
    {
        Guid applicationId;
        var ownerEmail = $"billing-owner-{Guid.NewGuid():N}@aiursoft.com";
        var financeEmail = $"billing-finance-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var owner = new User { UserName = ownerEmail.Split('@')[0], Email = ownerEmail, DisplayName = "Billing Draft Owner", AvatarRelativePath = User.DefaultAvatarPath };
            var finance = new User { UserName = financeEmail.Split('@')[0], Email = financeEmail, DisplayName = "Billing Finance", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await userManager.CreateAsync(owner, password)).Succeeded);
            Assert.IsTrue((await userManager.CreateAsync(finance, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.AddRange(
                new IdentityUserClaim<string> { UserId = finance.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanApproveInvoiceApplications },
                new IdentityUserClaim<string> { UserId = finance.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanIssueSalesInvoices });
            var company = new CompanyEntity { CompanyName = "Draft Seller", EntityCode = $"DRAFT-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"DRAFT-{Guid.NewGuid():N}", LegalName = "Draft Customer" };
            var project = new Project { Code = $"D-{Guid.NewGuid():N}"[..20], Name = "Draft Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = owner.Id };
            var contract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..20], Name = "Draft Contract", Project = project, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m, Status = SalesContractStatus.Active };
            var application = new InvoiceApplication { ApplicationNo = $"IA-{Guid.NewGuid():N}"[..20], SalesContract = contract, ApplicantId = owner.Id, ApplicantDisplayName = owner.DisplayName, RequestedAmount = 100m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date };
            db.Add(application);
            await db.SaveChangesAsync();
            applicationId = application.Id;
        }
        await LoginAsAsync(financeEmail, password);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/Billing/ApplicationDetails/{applicationId}")).StatusCode);
    }

    [TestMethod]
    public async Task UnrelatedUserCannotReadDraftInvoiceApplication()
    {
        Guid applicationId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Private Billing Seller", EntityCode = $"PRIVATE-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"PRIVATE-{Guid.NewGuid():N}", LegalName = "Private Billing Customer" };
            var project = new Project { Code = $"P-{Guid.NewGuid():N}"[..20], Name = "Private Billing Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var contract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..20], Name = "Private Contract", Project = project, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m, Status = SalesContractStatus.Active };
            var application = new InvoiceApplication { ApplicationNo = $"IA-{Guid.NewGuid():N}"[..20], SalesContract = contract, ApplicantId = admin.Id, ApplicantDisplayName = admin.DisplayName, RequestedAmount = 100m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date };
            db.Add(application);
            await db.SaveChangesAsync();
            applicationId = application.Id;
        }
        await RegisterAndLoginAsync();
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/Billing/ApplicationDetails/{applicationId}")).StatusCode);
    }
}
