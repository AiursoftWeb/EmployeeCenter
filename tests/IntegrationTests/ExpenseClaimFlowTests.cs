using System.Globalization;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Controllers;
using Aiursoft.EmployeeCenter.Models.ExpenseClaimViewModels;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Primitives;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ExpenseClaimFlowTests : TestBase
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultiItemExpenseClaimCompletesProjectFinanceAndPaymentFlow(bool correctReturnedClaim)
    {
        var submitterEmail = $"expense-submitter-{Guid.NewGuid():N}@aiursoft.com";
        var approverEmail = $"expense-approver-{Guid.NewGuid():N}@aiursoft.com";
        var financeEmail = $"expense-finance-{Guid.NewGuid():N}@aiursoft.com";
        var cashierEmail = $"expense-cashier-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        const string bankName = "Synthetic Expense Bank";
        const string accountName = "Expense Test Payee";
        const string bankAccountNumber = "TEST-EXP-9876";
        string submitterId;
        string approverId;
        string financeId;
        string cashierId;
        int companyId;
        int costObjectId;
        int bankAccountId;
        int expenseAccountId;

        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var submitter = CreateExpenseActor(submitterEmail, "Expense Submitter");
            submitter.BankName = bankName;
            submitter.BankAccountName = accountName;
            submitter.BankAccount = bankAccountNumber;
            var approver = CreateExpenseActor(approverEmail, "Project Approver");
            var finance = CreateExpenseActor(financeEmail, "Expense Finance Approver");
            var cashier = CreateExpenseActor(cashierEmail, "Expense Cashier");
            foreach (var actor in new[] { submitter, approver, finance, cashier })
            {
                Assert.IsTrue((await userManager.CreateAsync(actor, password)).Succeeded);
            }
            Assert.IsTrue((await userManager.AddClaimAsync(submitter, new Claim(AppPermissions.Type, AppPermissionNames.CanSubmitReimbursement))).Succeeded);
            Assert.IsTrue((await userManager.AddClaimAsync(finance, new Claim(AppPermissions.Type, AppPermissionNames.CanApproveReimbursement))).Succeeded);
            Assert.IsTrue((await userManager.AddClaimAsync(cashier, new Claim(AppPermissions.Type, AppPermissionNames.CanExecutePayments))).Succeeded);
            submitterId = submitter.Id;
            approverId = approver.Id;
            financeId = finance.Id;
            cashierId = cashier.Id;

            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var company = new CompanyEntity { CompanyName = "Expense Flow Company", EntityCode = $"EXP-{Guid.NewGuid():N}", CustomerCode = $"EXP-C-{Guid.NewGuid():N}", CanOwnProjects = true, CanBeCustomer = true };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Expense Flow Customer", CompanyEntity = company };
            var project = new Project
            {
                Code = $"PRJ-2026-{Random.Shared.Next(1000, 9999)}",
                Name = "Expense Flow Project",
                Type = ProjectType.SoftwareDevelopment,
                Status = ProjectStatus.Active,
                Customer = customer,
                OwningCompanyEntity = company,
                ManagerId = approver.Id
            };
            var costObject = new CostObject
            {
                Code = project.Code,
                Name = project.Name,
                Kind = CostObjectKind.Project,
                CompanyEntity = company,
                Project = project
            };
            project.CostObject = costObject;
            project.Members.Add(new ProjectMember
            {
                UserId = submitter.Id,
                UserDisplayName = submitter.DisplayName,
                Role = ProjectMemberRole.Member
            });
            db.Add(project);
            await db.SaveChangesAsync();
            companyId = company.Id;
            costObjectId = costObject.Id;
            var bankAccount = new FinanceAccount
            {
                AccountName = "HTTP Expense Bank",
                AccountType = FinanceAccountType.Asset,
                CompanyEntityId = companyId,
                Currency = "CNY"
            };
            var expenseAccount = new FinanceAccount
            {
                AccountName = "HTTP Expense Cost",
                AccountType = FinanceAccountType.Expense,
                CompanyEntityId = companyId,
                Currency = "CNY"
            };
            db.FinanceAccounts.AddRange(bankAccount, expenseAccount);
            await db.SaveChangesAsync();
            bankAccountId = bankAccount.Id;
            expenseAccountId = expenseAccount.Id;
        }

        await LoginAsAsync(submitterEmail, password);
        var createResponse = await PostForm("/ExpenseClaims/Create", new Dictionary<string, string>
        {
            ["Title"] = "Customer travel expenses",
            ["Purpose"] = "On-site project meeting",
            ["Currency"] = "CNY",
            ["CompanyEntityId"] = companyId.ToString()
        });
        Assert.AreEqual(HttpStatusCode.Found, createResponse.StatusCode);

        Guid claimId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            claimId = (await db.ExpenseClaims.SingleAsync(claim =>
                claim.SubmitterId == submitterId && claim.Title == "Customer travel expenses")).Id;
        }

        var addItemResponse = await PostForm($"/ExpenseClaims/AddItem/{claimId}", new Dictionary<string, string>
        {
            ["ExpenseDate"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"),
            ["CategoryCode"] = "Transport",
            ["Description"] = "Train to customer",
            ["TransportOrigin"] = "Suzhou",
            ["TransportDestination"] = "Shanghai",
            ["TransportMode"] = "1",
            ["Merchant"] = "Taxi Co.",
            ["OriginalAmount"] = "120",
            ["OriginalCurrency"] = "CNY",
            ["ExchangeRate"] = "1",
            ["ReimbursableAmount"] = "120",
            ["PaymentSource"] = ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            ["PaidById"] = "forged-payer",
            ["CostObjectId"] = costObjectId.ToString()
        }, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, addItemResponse.StatusCode);
        StringAssert.Contains(addItemResponse.Headers.Location!.OriginalString, "newItem=");
        StringAssert.Contains(addItemResponse.Headers.Location!.OriginalString, "#expense-item-");
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var storedItem = await db.ExpenseItems.SingleAsync(item => item.ExpenseClaimId == claimId);
            Assert.AreEqual(submitterId, storedItem.PaidById);
            Assert.AreEqual(ExpensePaymentSourceCodes.EmployeePersonalAdvance, storedItem.PaymentMethod);
            Assert.AreEqual(costObjectId, storedItem.CostObjectId);
            Assert.AreEqual(0, await db.ExpenseCostAllocations.CountAsync(value => value.ExpenseItemId == storedItem.Id));
        }

        var invoiceId = await PrepareInvoiceOverHttpAsync(claimId, submitterId);
        long version;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            version = await db.ExpenseClaims.Where(claim => claim.Id == claimId).Select(claim => claim.Version).SingleAsync();
        }
        var submitResponse = await PostForm($"/ExpenseClaims/Submit/{claimId}", new Dictionary<string, string>
        {
            ["version"] = version.ToString()
        }, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, submitResponse.StatusCode);
        var submittedPage = WebUtility.HtmlDecode(await Http.GetStringAsync(submitResponse.Headers.Location!));
        StringAssert.Contains(submittedPage, "Expense claim submitted successfully and is awaiting automatic invoice recognition.");
        StringAssert.Contains(submittedPage, "Invoice recognition in progress");

        long projectTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var claim = await db.ExpenseClaims.FindAsync(claimId);
            Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, claim?.BusinessStatus);
            Assert.AreEqual(120m, claim?.SubmittedTotal);
            Assert.AreEqual(0, await db.ExpenseApprovalTasks.CountAsync(item => item.ExpenseClaimId == claimId));
            await ConfirmInvoiceAndPromoteClaimAsync(scope.ServiceProvider, claimId, invoiceId);
            var task = await db.ExpenseApprovalTasks.SingleAsync(item =>
                item.ExpenseClaimId == claimId && item.StepType == ExpenseApprovalStepType.ProjectManager);
            Assert.AreEqual(approverId, task.AssigneeUserId);
            projectTaskId = task.Id;
        }

        await LoginAsAsync(approverEmail, password);
        var reviewerHtml = WebUtility.HtmlDecode(await Http.GetStringAsync($"/ExpenseClaims/Details/{claimId}"));
        StringAssert.Contains(reviewerHtml, "data-expense-transport-detail");
        StringAssert.Contains(reviewerHtml, "Suzhou"); StringAssert.Contains(reviewerHtml, "Shanghai");
        StringAssert.Contains(reviewerHtml, "High-speed rail / EMU");
        var approveProjectResponse = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
        {
            ["TaskId"] = projectTaskId.ToString(),
            ["Action"] = ExpenseApprovalTaskStatus.Approved.ToString(),
            ["Comment"] = "Project expense confirmed"
        }, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, approveProjectResponse.StatusCode);

        await LoginAsAsync(financeEmail, password);
        long financeTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            financeTaskId = (await db.ExpenseApprovalTasks.SingleAsync(item =>
                item.ExpenseClaimId == claimId && item.StepType == ExpenseApprovalStepType.Finance)).Id;
        }
        if (correctReturnedClaim)
        {
            using (var scope = Server.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var link = await db.AttachmentLinks.SingleAsync(value => value.OwnerId == claimId.ToString());
                link.RemovedAt = DateTime.UtcNow;
                var document = await db.InvoiceDocuments.SingleAsync(value => value.Id == invoiceId);
                document.VerificationStatus = InvoiceVerificationStatus.Pending;
                await db.SaveChangesAsync();
            }
            var blocked = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
            {
                ["TaskId"] = financeTaskId.ToString(), ["Action"] = "Approved", ["Comment"] = "Must fail"
            }, $"/ExpenseClaims/Details/{claimId}");
            var blockedReason = await blocked.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.BadRequest, blocked.StatusCode, blockedReason);
            StringAssert.Contains(blockedReason, ExpenseInvoiceCompliance.RequiredMessage);
            var returned = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
            {
                ["TaskId"] = financeTaskId.ToString(), ["Action"] = "Returned", ["Comment"] = "Please correct the invoice"
            }, $"/ExpenseClaims/Details/{claimId}");
            Assert.AreEqual(HttpStatusCode.Found, returned.StatusCode);
            await LoginAsAsync(submitterEmail, password);
            using (var scope = Server.Services.CreateScope())
                version = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseClaims.FindAsync(claimId))!.Version;
            var edit = await PostForm("/ExpenseClaims/Edit", new Dictionary<string, string>
            {
                ["Id"] = claimId.ToString(), ["Version"] = version.ToString(), ["Title"] = "Corrected customer expenses",
                ["Currency"] = "CNY", ["CompanyEntityId"] = companyId.ToString()
            }, $"/ExpenseClaims/Edit/{claimId}");
            Assert.AreEqual(HttpStatusCode.Found, edit.StatusCode);
            var replacementInvoiceId = await PrepareInvoiceOverHttpAsync(claimId, submitterId);
            Assert.AreNotEqual(invoiceId, replacementInvoiceId);
            using (var scope = Server.Services.CreateScope())
                version = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseClaims.FindAsync(claimId))!.Version;
            var resubmit = await PostForm($"/ExpenseClaims/Submit/{claimId}", new Dictionary<string, string>
            {
                ["version"] = version.ToString()
            }, $"/ExpenseClaims/Details/{claimId}");
            Assert.AreEqual(HttpStatusCode.Found, resubmit.StatusCode);
            using (var scope = Server.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var claimForGate = (await db.ExpenseClaims.FindAsync(claimId))!;
                Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, claimForGate.BusinessStatus);
                await ConfirmInvoiceAndPromoteClaimAsync(scope.ServiceProvider, claimId, replacementInvoiceId);
                Assert.AreEqual(InvoiceVerificationStatus.Pending, (await db.InvoiceDocuments.FindAsync(invoiceId))!.VerificationStatus);
                projectTaskId = (await db.ExpenseApprovalTasks.SingleAsync(task => task.ExpenseClaimId == claimId &&
                    task.Attempt == 2 && task.StepType == ExpenseApprovalStepType.ProjectManager)).Id;
                financeTaskId = (await db.ExpenseApprovalTasks.SingleAsync(task => task.ExpenseClaimId == claimId &&
                    task.Attempt == 2 && task.StepType == ExpenseApprovalStepType.Finance)).Id;
            }
            await LoginAsAsync(approverEmail, password);
            var secondPm = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
            {
                ["TaskId"] = projectTaskId.ToString(), ["Action"] = "Approved", ["Comment"] = "Corrected"
            }, $"/ExpenseClaims/Details/{claimId}");
            Assert.AreEqual(HttpStatusCode.Found, secondPm.StatusCode);
            await LoginAsAsync(financeEmail, password);
        }
        var financeResponse = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
        {
            ["TaskId"] = financeTaskId.ToString(),
            ["Action"] = ExpenseApprovalTaskStatus.Approved.ToString(),
            ["Comment"] = "Finance approved with adjustment",
            ["ApprovedTotal"] = "110"
        }, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, financeResponse.StatusCode, await financeResponse.Content.ReadAsStringAsync());

        Guid paymentId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var financeTask = await db.ExpenseApprovalTasks.SingleAsync(task => task.Id == financeTaskId);
            Assert.AreEqual(financeId, financeTask.ActedById);
            var payment = await db.Payments.SingleAsync(payment => payment.ExpenseClaimId == claimId);
            paymentId = payment.Id;
            Assert.AreEqual(submitterId, payment.PayeeUserId);
            Assert.AreEqual(110m, payment.Amount);
            Assert.AreEqual(bankName, payment.RecipientBankNameSnapshot);
            Assert.AreEqual(accountName, payment.RecipientAccountNameSnapshot);
            Assert.AreEqual(bankAccountNumber, payment.RecipientBankAccountSnapshot);
            Assert.AreEqual("9876", payment.RecipientAccountLast4);
            Assert.AreEqual(PaymentBusinessStatus.Approved, payment.BusinessStatus);
            Assert.AreEqual(PaymentEvidenceStatus.Pending, payment.EvidenceStatus);
            Assert.IsNull(payment.LedgerTransactionId);
        }

        await LoginAsAsync(cashierEmail, password);
        var paymentDetailsUrl = $"/Payments/Details/{paymentId}";
        var paymentDetails = await Http.GetStringAsync(paymentDetailsUrl);
        StringAssert.Contains(paymentDetails, "9876");
        Assert.DoesNotContain(bankAccountNumber, paymentDetails);
        var transferReference = $"TEST-TRANSFER-{Guid.NewGuid():N}";
        var executionFields = new Dictionary<string, string>
        {
            ["sourceAccountId"] = bankAccountId.ToString(),
            ["destinationAccountId"] = expenseAccountId.ToString(),
            ["BankTransferReference"] = transferReference
        };
        using var missingVoucher = await PostForm($"/Payments/Execute/{paymentId}", executionFields, paymentDetailsUrl);
        var missingVoucherReason = await missingVoucher.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.BadRequest, missingVoucher.StatusCode, missingVoucherReason);
        StringAssert.Contains(missingVoucherReason, "Upload the payment voucher before executing an employee reimbursement.");

        var voucherBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAACCAIAAAAW4yFwAAAAEElEQVR4nGP4z8DAxMDAAAAHCQEClNBcOwAAAABJRU5ErkJggg==");
        var voucherPath = await UploadExpenseVoucherAsync(voucherBytes);
        executionFields["PaymentVoucherPath"] = voucherPath;
        using var paidResponse = await PostForm($"/Payments/Execute/{paymentId}", executionFields, paymentDetailsUrl);
        Assert.AreEqual(HttpStatusCode.Found, paidResponse.StatusCode, await paidResponse.Content.ReadAsStringAsync());
        using var voucherPreview = await Http.GetAsync($"/Payments/PreviewVoucher/{paymentId}");
        Assert.AreEqual(HttpStatusCode.OK, voucherPreview.StatusCode);
        Assert.AreEqual("image/png", voucherPreview.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual(voucherBytes, await voucherPreview.Content.ReadAsByteArrayAsync());

        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var claim = await db.ExpenseClaims.FindAsync(claimId);
            Assert.AreEqual(ExpenseClaimBusinessStatus.Paid, claim?.BusinessStatus);
            Assert.AreEqual(ExpenseApprovalStatus.Approved, claim?.ApprovalStatus);
            Assert.AreEqual(ExpensePaymentStatus.Paid, claim?.PaymentStatus);
            Assert.AreEqual(110m, claim?.ApprovedTotal);
            var payment = await db.Payments.SingleAsync(item => item.Id == paymentId);
            Assert.AreEqual(PaymentBusinessStatus.Paid, payment.BusinessStatus);
            Assert.IsNotNull(payment.LedgerTransactionId);
            Assert.AreEqual(cashierId, payment.ExecutedById);
            Assert.AreEqual(cashierId, payment.EvidenceSubmittedById);
            Assert.AreEqual(PaymentEvidenceStatus.Complete, payment.EvidenceStatus);
            Assert.AreEqual(transferReference, payment.BankTransferReference);
            Assert.AreEqual(voucherPath, payment.PaymentVoucherPath);
            Assert.AreEqual(bankAccountNumber, payment.RecipientBankAccountSnapshot);
            Assert.AreEqual(ProjectCostStatus.Actual, await db.ProjectCosts
                .Where(cost => cost.SourceType == ProjectCostSourceType.ExpenseClaim && cost.SourceId == claimId.ToString())
                .Select(cost => cost.Status).SingleAsync());
            Assert.IsTrue(await db.AuditEntries.AnyAsync(entry =>
                entry.TargetType == "Payment" && entry.TargetId == paymentId.ToString() && entry.Action == "Paid"));
        }

        await LoginAsAsync(submitterEmail, password);
        var legacyResponse = await Http.GetAsync("/Reimbursement/Index");
        Assert.AreEqual(HttpStatusCode.OK, legacyResponse.StatusCode);
    }

    private static User CreateExpenseActor(string email, string displayName) => new()
    {
        UserName = email.Split('@')[0],
        Email = email,
        DisplayName = displayName,
        AvatarRelativePath = User.DefaultAvatarPath
    };

    private async Task<string> UploadExpenseVoucherAsync(byte[] content)
    {
        var uploadUrl = GetService<StorageService>().GetUploadUrl(
            "ledger-vouchers", isVault: true, maxSizeInMb: 20, allowedExtensions: "jpg jpeg png pdf");
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(content), "file", $"synthetic-receipt-{Guid.NewGuid():N}.png");
        using var response = await Http.PostAsync(uploadUrl, form);
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);
        using var result = JsonDocument.Parse(body);
        var path = result.RootElement.GetProperty("Path").GetString();
        Assert.IsNotNull(path);
        return path;
    }

    private static async Task ConfirmInvoiceAndPromoteClaimAsync(IServiceProvider services, Guid claimId, Guid documentId)
    {
        // Simulate OCR completion only for the invoice attached for this submission.
        var db = services.GetRequiredService<EmployeeCenterDbContext>();
        var document = await db.InvoiceDocuments.SingleAsync(value => value.Id == documentId && value.ExpenseClaimId == claimId);
        document.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
        document.ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed;
        document.DuplicateStatus = InvoiceDuplicateStatus.Clear;
        document.ConfirmedFileSha256 = document.FileSha256;
        document.IdentityFingerprint = InvoiceDocumentService.ComputeIdentityFingerprint(document.InvoiceCode, document.InvoiceNumber!, document.SellerTaxIdentifier!);
        await db.SaveChangesAsync();
        var outcome = await services.GetRequiredService<ExpenseOcrValidationService>().EvaluateAsync(claimId);
        Assert.AreEqual(ExpenseOcrGateOutcome.Promoted, outcome);
    }

    private async Task<long> GetOnlyExpenseItemIdAsync(Guid claimId)
    {
        using var scope = Server!.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseItems
            .Where(item => item.ExpenseClaimId == claimId && !item.IsDeleted).Select(item => item.Id).SingleAsync();
    }

    private async Task<Guid> PrepareInvoiceOverHttpAsync(Guid claimId, string submitterId, string amount = "120")
    {
        var identity = Guid.NewGuid().ToString("N");
        var path = $"business-attachments/{submitterId}/{identity}.pdf";
        using (var scope = Server!.Services.CreateScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StorageService>();
            await using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"%PDF-1.4 invoice {identity}"));
            await storage.SaveFromStream(path, content, isVault: true);
        }
        var request = new HttpRequestMessage(HttpMethod.Post, $"/ExpenseClaims/RegisterEvidence/{claimId}")
        {
            Content = JsonContent.Create(new
            {
                expenseItemId = await GetOnlyExpenseItemIdAsync(claimId),
                storagePath = path,
                originalFileName = $"{identity}.pdf",
                category = AttachmentCategory.Invoice
            })
        };
        request.Headers.Add("RequestVerificationToken", await GetAntiCsrfToken($"/ExpenseClaims/Details/{claimId}"));
        using var upload = await Http.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, upload.StatusCode, await upload.Content.ReadAsStringAsync());
        Guid documentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var document = await db.InvoiceDocuments.SingleAsync(value => value.ExpenseClaimId == claimId && value.PrimaryAttachment!.StoragePath == path);
            var claim = (await db.ExpenseClaims.FindAsync(claimId))!;
            Assert.IsTrue(claim.BusinessStatus is ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned);
            document.DocumentType = InvoiceDocumentType.Electronic;
            document.InvoiceNumber = identity;
            document.SellerName = identity;
            document.SellerTaxIdentifier = identity;
            document.IssueDate = new DateTime(2026, 8, 1);
            document.GrossAmount = decimal.Parse(amount, CultureInfo.InvariantCulture);
            document.Currency = "CNY";
            documentId = document.Id;
            await db.SaveChangesAsync();
        }
        var page = WebUtility.HtmlDecode(await Http.GetStringAsync($"/ExpenseClaims/Details/{claimId}"));
        Assert.IsFalse(page.Contains("RequestNoInvoice", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("ReviewNoInvoice", StringComparison.Ordinal));
        return documentId;
    }

    [TestMethod]
    public async Task ExpenseItemHttpRejectsMissingOrUnknownPaymentSource()
    {
        await LoginAsAdmin();
        Guid claimId;
        int costObjectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleOrDefaultAsync(user => user.UserName == "admin")
                ?? throw new InvalidOperationException("Admin user was not seeded.");
            var company = new CompanyEntity { CompanyName = "Payment Source Company", EntityCode = $"PS-{Guid.NewGuid():N}", CanOwnProjects = true };
            var customerCompany = new CompanyEntity { CompanyName = "Payment Source Customer Company", EntityCode = $"PSC-{Guid.NewGuid():N}", CustomerCode = $"PSC-{Guid.NewGuid():N}", CanBeCustomer = true };
            var project = new Project { Code = $"PSP-{Random.Shared.Next(1000, 9999)}", Name = "Payment Source Project", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = new Customer { Code = customerCompany.CustomerCode!, LegalName = "Payment Source Customer", CompanyEntity = customerCompany }, OwningCompanyEntity = company, ManagerId = admin.Id };
            var costObject = new CostObject { Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project, CompanyEntity = company, Project = project };
            project.CostObject = costObject;
            project.Members.Add(new ProjectMember { UserId = admin.Id, UserDisplayName = admin.DisplayName, Role = ProjectMemberRole.Member });
            var claim = new ExpenseClaim { ClaimNo = $"EXP-PS-{Guid.NewGuid():N}", SubmitterId = admin.Id, SubmitterDisplayName = admin.DisplayName, CompanyEntity = company, Title = "Payment source validation", ClaimCurrency = "CNY" };
            db.AddRange(project, claim);
            await db.SaveChangesAsync();
            claimId = claim.Id;
            costObjectId = costObject.Id;
        }

        var fields = new Dictionary<string, string>
        {
            ["ExpenseDate"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["CategoryCode"] = "Other",
            ["Description"] = "Invalid payment source", ["OriginalAmount"] = "10", ["OriginalCurrency"] = "CNY",
            ["ExchangeRate"] = "1", ["ReimbursableAmount"] = "10", ["CostObjectId"] = costObjectId.ToString()
        };
        var missing = await PostForm($"/ExpenseClaims/AddItem/{claimId}", fields, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, missing.StatusCode);
        fields["PaymentSource"] = "Personal card";
        var unknown = await PostForm($"/ExpenseClaims/AddItem/{claimId}", fields, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, unknown.StatusCode);

        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(0, await verifyDb.ExpenseItems.CountAsync(item => item.ExpenseClaimId == claimId));
    }

    [TestMethod]
    public async Task CategoryAwareFormRendersSectionsAndCraftedVehiclePostsStayAuthoritative()
    {
        await LoginAsAdmin();
        Guid claimId;
        int costObjectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Vehicle Expense Company", EntityCode = $"VEH-{Guid.NewGuid():N}", CanOwnProjects = true };
            var customerCompany = new CompanyEntity { CompanyName = "Vehicle Customer Company", EntityCode = $"VEH-C-{Guid.NewGuid():N}", CustomerCode = $"VEH-C-{Guid.NewGuid():N}", CanBeCustomer = true };
            var customer = new Customer { Code = customerCompany.CustomerCode!, LegalName = "Vehicle Customer", CompanyEntity = customerCompany };
            var project = new Project { Code = $"VEH-P-{Random.Shared.Next(1000, 9999)}", Name = "Vehicle Expense Project", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var costObject = new CostObject { Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project, CompanyEntity = company, Project = project };
            project.CostObject = costObject;
            project.Members.Add(new ProjectMember { UserId = admin.Id, UserDisplayName = admin.DisplayName, Role = ProjectMemberRole.Member });
            var claim = new ExpenseClaim { ClaimNo = $"EXP-VEH-{Guid.NewGuid():N}", SubmitterId = admin.Id, SubmitterDisplayName = admin.DisplayName, CompanyEntity = company, Title = "Vehicle expense claim", ClaimCurrency = "CNY" };
            db.AddRange(project, claim); await db.SaveChangesAsync();
            claimId = claim.Id;
            costObjectId = costObject.Id;
        }

        var detailsResponse = await Http.GetAsync($"/ExpenseClaims/Details/{claimId}");
        var html = await detailsResponse.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, detailsResponse.StatusCode);
        StringAssert.Contains(html, "<option value=\"\">-- Select Category --</option>");
        StringAssert.Contains(html, "name=\"PaymentSource\"");
        StringAssert.Contains(html, "<option value=\"\">-- Select Payment Source --</option>");
        Assert.AreEqual(1, Regex.Matches(html, $"value=\"{ExpensePaymentSourceCodes.EmployeePersonalAdvance}\"").Count);
        Assert.AreEqual(1, Regex.Matches(html, $"value=\"{ExpensePaymentSourceCodes.CompanyBankTransfer}\"").Count);
        Assert.IsFalse(html.Contains("name=\"PaymentMethod\""));
        Assert.IsFalse(html.Contains("name=\"PaidById\""));
        StringAssert.Contains(html, "Paid personally by the claim submitter; included in employee reimbursement.");
        StringAssert.Contains(html, "Already paid by the company; recorded as project cost and excluded from employee reimbursement.");
        foreach (var category in new[] { "Transport", "PrivateCar", "Fuel", "Toll", "Parking", "Lodging", "Meal", "RideHailing", "ProjectPurchase" })
            Assert.AreEqual(1, Regex.Matches(html, $"data-expense-category-section=\"{category}\"").Count, $"Missing or duplicated {category} section.");
        Assert.AreEqual(1, Regex.Matches(html, "scripts/expense-category-form\\.js").Count);
        Assert.AreEqual(1, Regex.Matches(html, "scripts/lodging-city-combobox\\.js").Count);
        StringAssert.Contains(html, "data-lodging-city-combobox");
        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync("/Culture/Set?culture=zh-CN&returnUrl=/")).StatusCode);
        var chineseHtml = WebUtility.HtmlDecode(await Http.GetStringAsync($"/ExpenseClaims/Details/{claimId}"));
        StringAssert.Contains(chineseHtml, "销售方／收款方");
        StringAssert.Contains(chineseHtml, "业务性质");
        StringAssert.Contains(chineseHtml, "用餐地点");
        StringAssert.Contains(chineseHtml, "添加项目报销费用明细");
        var chineseAddItemForm = Regex.Match(chineseHtml, "<form[^>]*action=\"[^\"]*/ExpenseClaims/AddItem/[^\"]*\"[\\s\\S]*?</form>").Value;
        StringAssert.Contains(chineseAddItemForm, ">添加</button>");
        StringAssert.Contains(html, "role=\"combobox\"");
        StringAssert.Contains(html, "name=\"LodgingCityCode\"");
        StringAssert.Contains(html, "data-expense-category-section=\"Fuel\"");
        StringAssert.Contains(html, "Seller / Payee");
        StringAssert.Contains(html, "Business Nature");
        StringAssert.Contains(html, "Dining location");
        StringAssert.Contains(html, "Client Business Meal");
        Assert.IsFalse(html.Contains("value=\"Procurement\"", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("name=\"FuelTaxRatePercent\"", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("name=\"RouteOrTollStation\"", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("name=\"TripStartedAt\"", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("name=\"TripEndedAt\"", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("name=\"RideHailingDistanceKm\"", StringComparison.Ordinal));
        StringAssert.Contains(html, "fieldset class=\"border rounded p-3 mb-3\" data-expense-category-section");

        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync("/Culture/Set?culture=en-GB&returnUrl=/")).StatusCode);
        html = WebUtility.HtmlDecode(await Http.GetStringAsync($"/ExpenseClaims/Details/{claimId}"));
        StringAssert.Contains(html, "Add Project Reimbursement Expense Item");
        var addItemForm = Regex.Match(html, "<form[^>]*action=\"[^\"]*/ExpenseClaims/AddItem/[^\"]*\"[\\s\\S]*?</form>").Value;
        StringAssert.Contains(addItemForm, ">Add</button>");
        var common = new Dictionary<string, string>
        {
            ["ExpenseDate"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["OriginalCurrency"] = "CNY",
            ["ExchangeRate"] = "99", ["ReimbursableAmount"] = "999999", ["PaymentSource"] = ExpensePaymentSourceCodes.EmployeePersonalAdvance, ["CostObjectId"] = costObjectId.ToString()
        };
        var privateCar = new Dictionary<string, string>(common)
        {
            ["CategoryCode"] = ExpenseCategoryCodes.PrivateCar, ["Description"] = "Crafted mileage", ["OriginalAmount"] = "999999",
            ["PrivateCarOrigin"] = "Office", ["PrivateCarDestination"] = "Customer", ["PrivateCarDistanceKm"] = "150", ["RatePerKm"] = "2"
        };
        var privateResponse = await PostForm($"/ExpenseClaims/AddItem/{claimId}", privateCar, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, privateResponse.StatusCode);

        var fuel = new Dictionary<string, string>(common)
        {
            ["CategoryCode"] = ExpenseCategoryCodes.Fuel, ["Description"] = "Fuel invoice", ["OriginalAmount"] = "3000",
            ["FuelTaxRatePercent"] = "13", ["FuelOrigin"] = "Shanghai", ["FuelDestination"] = "Beijing", ["FuelDistanceKm"] = "1500", // Forged legacy field is intentionally ignored.
            ["PrivateCarOrigin"] = "forged", ["PrivateCarDestination"] = "forged", ["PrivateCarDistanceKm"] = "1", ["RatePerKm"] = "1"
        };
        var fuelResponse = await PostForm($"/ExpenseClaims/AddItem/{claimId}", fuel, tokenUrl: $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, fuelResponse.StatusCode);

        var toll = new Dictionary<string, string>(common)
        {
            ["CategoryCode"] = ExpenseCategoryCodes.Toll, ["Description"] = "Toll receipt", ["OriginalAmount"] = "100",
            ["TollOrigin"] = "Suzhou", ["TollDestination"] = "Shanghai", ["RouteOrTollStation"] = "Forged G2 station"
        };
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", toll, tokenUrl: $"/ExpenseClaims/Details/{claimId}")).StatusCode);

        var countBeforeInvalidLodging = 0;
        var lodging = new Dictionary<string, string>(common)
        {
            ["CategoryCode"] = ExpenseCategoryCodes.Lodging, ["Description"] = "Standard lodging", ["OriginalAmount"] = "800",
            ["CheckInDate"] = DateTime.UtcNow.Date.AddDays(-2).ToString("yyyy-MM-dd"), ["CheckOutDate"] = DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd"),
            ["City"] = "forged city", ["LodgingCityCode"] = "320500", ["HotelName"] = "Catalog hotel"
        };
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", lodging, tokenUrl: $"/ExpenseClaims/Details/{claimId}")).StatusCode);
        using (var countScope = Server.Services.CreateScope())
            countBeforeInvalidLodging = await countScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseItems.CountAsync(item => item.ExpenseClaimId == claimId);
        lodging["Description"] = "Invalid lodging";
        lodging["LodgingCityCode"] = "999999";
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", lodging, tokenUrl: $"/ExpenseClaims/Details/{claimId}")).StatusCode);
        using (var countScope = Server.Services.CreateScope())
            Assert.AreEqual(countBeforeInvalidLodging, await countScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseItems.CountAsync(item => item.ExpenseClaimId == claimId));
        lodging["Description"] = "Custom lodging";
        lodging["City"] = "  Seattle  ";
        lodging["LodgingCityCode"] = "";
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", lodging, tokenUrl: $"/ExpenseClaims/Details/{claimId}")).StatusCode);

        var rejectedProcurement = new Dictionary<string, string>(common)
        {
            ["CategoryCode"] = "Procurement", ["Description"] = "Forged procurement", ["OriginalAmount"] = "10"
        };
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", rejectedProcurement, tokenUrl: $"/ExpenseClaims/Details/{claimId}")).StatusCode);

        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.ChangeTracker.Clear();
            var items = await db.ExpenseItems.Include(value => value.PrivateCarDetail).Include(value => value.FuelDetail).Include(value => value.TollDetail)
                .Where(value => value.ExpenseClaimId == claimId).OrderBy(value => value.Sequence).ToListAsync();
            Assert.HasCount(5, items);
            Assert.AreEqual(300m, items[0].OriginalAmount);
            Assert.AreEqual(3000m, items[1].OriginalAmount);
            Assert.AreEqual(0m, items[1].FuelDetail?.TaxRate);
            Assert.AreEqual(1500m, items[1].FuelDetail?.DistanceKm);
            Assert.IsNull(items[1].PrivateCarDetail);
            Assert.IsNull(items[2].TollDetail?.RouteOrTollStation);
            items[2].TollDetail!.RouteOrTollStation = "G2 station";
            await db.SaveChangesAsync();
            var lodgingDetails = await db.ExpenseLodgingDetails
                .Where(detail => detail.ExpenseItem!.ExpenseClaimId == claimId)
                .OrderBy(detail => detail.ExpenseItem!.Sequence).ToListAsync();
            Assert.HasCount(2, lodgingDetails);
            Assert.AreEqual("苏州市", lodgingDetails[0].City);
            Assert.AreEqual("320500", lodgingDetails[0].CityCode);
            Assert.AreEqual("江苏省", lodgingDetails[0].CityProvince);
            Assert.IsFalse(lodgingDetails[0].CityNeedsNormalization);
            Assert.AreEqual("Seattle", lodgingDetails[1].City);
            Assert.IsNull(lodgingDetails[1].CityCode);
            Assert.IsTrue(lodgingDetails[1].CityNeedsNormalization);
        }

        await Task.Delay(1);
        html = await (await Http.GetAsync($"/ExpenseClaims/Details/{claimId}?cityTest={Guid.NewGuid():N}")).Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Private Car Mileage Allowance");
        StringAssert.Contains(html, "Historical route / toll station");
        StringAssert.Contains(html, "G2 station");
        StringAssert.Contains(html, "150 km");
        Assert.IsFalse(html.Contains("13.00%", StringComparison.Ordinal));
        StringAssert.Contains(html, "1500 km");
        StringAssert.Contains(html, "&#x82CF;&#x5DDE;&#x5E02;");
        StringAssert.Contains(html, "&#x6C5F;&#x82CF;&#x7701;");
        StringAssert.Contains(html, "320500");
        StringAssert.Contains(html, "Seattle");
        StringAssert.Contains(html, "Pending normalization");
    }

    [TestMethod]
    public async Task TransportHttpRequiresRouteAndModePreservesTicketAmountAndIgnoresUnrelatedFields()
    {
        await LoginAsAdmin();
        var (claimId, costObjectId, _) = await CreateTransportClaimFixtureAsync();
        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync("/Culture/Set?culture=en-GB&returnUrl=/")).StatusCode);
        var detailsUrl = $"/ExpenseClaims/Details/{claimId}";
        var html = WebUtility.HtmlDecode(await Http.GetStringAsync(detailsUrl));
        var section = Regex.Match(html, "<fieldset[^>]*data-expense-category-section=\"Transport\"[^>]*>[\\s\\S]*?</fieldset>").Value;
        StringAssert.Contains(section, "hidden");
        foreach (var field in new[] { "TransportOrigin", "TransportDestination", "TransportMode" })
        {
            var control = Regex.Match(section, $"<(?:input|select)[^>]*name=\"{field}\"[^>]*>").Value;
            StringAssert.Contains(control, "required");
            StringAssert.Contains(control, "disabled");
        }
        StringAssert.Contains(section, "<option value=\"\">-- Select transport mode --</option>");
        Assert.AreEqual(9, Regex.Matches(section, "<option ").Count);
        foreach (var mode in Enum.GetValues<ExpenseTransportMode>()) StringAssert.Contains(section, $"value=\"{(int)mode}\"");
        foreach (var (culture, addLabel, busLabel) in new[]
        {
            ("zh-CN", "添加项目报销费用明细", "公交"), ("zh-TW", "新增專案報銷費用明細", "公車"), ("zh-HK", "新增專案報銷費用明細", "巴士"),
            ("en-GB", "Add Project Reimbursement Expense Item", "Public bus")
        })
        {
            Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync($"/Culture/Set?culture={culture}&returnUrl=/")).StatusCode);
            var localized = WebUtility.HtmlDecode(await Http.GetStringAsync(detailsUrl));
            StringAssert.Contains(localized, addLabel); StringAssert.Contains(localized, busLabel);
            if (culture == "zh-CN")
                foreach (var label in new[] { "基本信息", "原币币种", "折算金额", "归属项目／成本对象", "按费用发生日期锁定汇率", "高铁／动车", "普通火车", "飞机", "长途汽车", "地铁", "轮渡" })
                    StringAssert.Contains(localized, label);
        }
        var transport = new Dictionary<string, string>
        {
            ["ExpenseDate"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"), ["OriginalCurrency"] = "CNY", ["OriginalAmount"] = "60",
            ["CategoryCode"] = ExpenseCategoryCodes.Transport, ["Description"] = "苏州至上海车票", ["CostObjectId"] = costObjectId.ToString(),
            ["PaymentSource"] = ExpensePaymentSourceCodes.EmployeePersonalAdvance, ["ExchangeRate"] = "999", ["ReimbursableAmount"] = "999",
            ["TransportOrigin"] = " 苏州 ", ["TransportDestination"] = " 上海 ", ["TransportMode"] = "1"
        };
        foreach (var (field, value) in new (string Field, string? Value)[]
        {
            ("TransportMode", null), ("TransportMode", ""), ("TransportMode", "0"), ("TransportMode", "999"), ("TransportMode", "invalid"),
            ("TransportOrigin", null), ("TransportOrigin", " "), ("TransportOrigin", new string('x', 201)),
            ("TransportDestination", null), ("TransportDestination", " "), ("TransportDestination", new string('x', 201))
        })
        {
            var invalid = new Dictionary<string, string>(transport);
            if (value == null) invalid.Remove(field); else invalid[field] = value;
            Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", invalid, detailsUrl)).StatusCode);
            using var scope = Server!.Services.CreateScope();
            Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseItems.CountAsync(item => item.ExpenseClaimId == claimId));
        }
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", transport, detailsUrl)).StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var item = await db.ExpenseItems.Include(value => value.TransportDetail).SingleAsync(value => value.ExpenseClaimId == claimId);
            Assert.AreEqual(60m, item.OriginalAmount); Assert.AreEqual(60m, item.ReimbursableAmount); Assert.AreEqual(1m, item.ExchangeRate);
            Assert.AreEqual("苏州", item.TransportDetail?.Origin); Assert.AreEqual("上海", item.TransportDetail?.Destination);
            Assert.AreEqual(ExpenseTransportMode.HighSpeedRail, item.TransportDetail?.Mode);
        }
        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync("/Culture/Set?culture=zh-CN&returnUrl=/")).StatusCode);
        html = WebUtility.HtmlDecode(await Http.GetStringAsync(detailsUrl));
        StringAssert.Contains(html, "data-expense-transport-detail");
        StringAssert.Contains(html, "苏州"); StringAssert.Contains(html, "上海"); StringAssert.Contains(html, "高铁／动车");
        foreach (var category in new[] { "Other", ExpenseCategoryCodes.Meal, ExpenseCategoryCodes.Lodging })
        {
            var unrelated = new Dictionary<string, string>(transport)
            {
                ["CategoryCode"] = category, ["Description"] = category, ["TransportMode"] = "invalid",
                ["TransportOrigin"] = new string('x', 201), ["TransportDestination"] = new string('x', 201),
                ["MealType"] = ExpenseMealNatureCodes.EmployeeWorkingMeal, ["AttendeeCount"] = "1", ["DiningLocation"] = "Cafeteria", ["BusinessPurpose"] = "Work meal", ["City"] = "Shanghai", ["HotelName"] = "Hotel",
                ["CheckInDate"] = DateTime.UtcNow.Date.AddDays(-2).ToString("yyyy-MM-dd"), ["CheckOutDate"] = DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd")
            };
            Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/AddItem/{claimId}", unrelated, detailsUrl)).StatusCode);
        }
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(4, await db.ExpenseItems.CountAsync(value => value.ExpenseClaimId == claimId));
            Assert.AreEqual(1, await db.ExpenseTransportDetails.CountAsync(value => value.ExpenseItem!.ExpenseClaimId == claimId));
        }
    }

    [TestMethod]
    public async Task LegacyTransportWithoutDetailStillRendersAndSubmitsWithRealMandatoryInvoice()
    {
        await LoginAsAdmin();
        var (claimId, costObjectId, actorId) = await CreateTransportClaimFixtureAsync();
        long version;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var claim = (await db.ExpenseClaims.FindAsync(claimId))!;
            claim.Items.Add(new ExpenseItem
            {
                Sequence = 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = ExpenseCategoryCodes.Transport,
                Description = "Historical transport", OriginalAmount = 60, ReimbursableAmount = 60,
                PaymentMethod = ExpensePaymentSourceCodes.EmployeePersonalAdvance, PaidById = actorId, PaidByDisplayName = claim.SubmitterDisplayName,
                CostObjectId = costObjectId
            });
            await db.SaveChangesAsync(); version = claim.Version;
        }
        var detailsUrl = $"/ExpenseClaims/Details/{claimId}";
        var html = await Http.GetStringAsync(detailsUrl);
        StringAssert.Contains(html, "Historical transport"); Assert.IsFalse(html.Contains("data-expense-transport-detail"));
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/Submit/{claimId}", new() { ["version"] = version.ToString() }, detailsUrl)).StatusCode);
        using (var scope = Server!.Services.CreateScope())
            Assert.AreEqual(ExpenseClaimBusinessStatus.Draft, (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseClaims.FindAsync(claimId))!.BusinessStatus);
        await PrepareInvoiceOverHttpAsync(claimId, actorId, "60");
        using (var scope = Server!.Services.CreateScope())
            version = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseClaims.FindAsync(claimId))!.Version;
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm($"/ExpenseClaims/Submit/{claimId}", new() { ["version"] = version.ToString() }, detailsUrl)).StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, (await db.ExpenseClaims.FindAsync(claimId))!.BusinessStatus);
            var document = await db.InvoiceDocuments.SingleAsync(value => value.ExpenseClaimId == claimId);
            document.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
            document.ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed;
            document.DuplicateStatus = InvoiceDuplicateStatus.Clear;
            document.ConfirmedFileSha256 = document.FileSha256;
            document.IdentityFingerprint ??= Aiursoft.EmployeeCenter.Services.Invoices.InvoiceDocumentService.ComputeIdentityFingerprint(
                document.InvoiceCode, document.InvoiceNumber!, document.SellerTaxIdentifier!);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Services.Expenses.ExpenseOcrValidationService>().EvaluateAsync(claimId);
            Assert.AreEqual(ExpenseClaimBusinessStatus.ProjectApproval, (await db.ExpenseClaims.FindAsync(claimId))!.BusinessStatus);
            Assert.AreEqual(0, await db.ExpenseTransportDetails.CountAsync(value => value.ExpenseItem!.ExpenseClaimId == claimId));
            Assert.AreEqual(0, await db.InvoiceAllocations.CountAsync(value => value.ExpenseItem!.ExpenseClaimId == claimId && value.Status == InvoiceAllocationStatus.Active));
        }
    }

    private async Task<(Guid ClaimId, int CostObjectId, string ActorId)> CreateTransportClaimFixtureAsync()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
        var reviewer = new User { UserName = $"transport-reviewer-{Guid.NewGuid():N}", DisplayName = "Transport reviewer", AvatarRelativePath = User.DefaultAvatarPath };
        db.Users.Add(reviewer);
        admin.ManagerId = reviewer.Id;
        var company = new CompanyEntity { CompanyName = "Transport company", EntityCode = $"TRANS-{Guid.NewGuid():N}", CanOwnProjects = true, CanBeCustomer = true, CustomerCode = $"TRANS-C-{Guid.NewGuid():N}" };
        var customer = new Customer { Code = company.CustomerCode, LegalName = "Transport customer", CompanyEntity = company };
        var project = new Project { Code = $"TRANS-P-{Guid.NewGuid():N}", Name = "Transport project", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
        var costObject = new CostObject { Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project, CompanyEntity = company, Project = project };
        project.CostObject = costObject;
        project.Members.Add(new ProjectMember { UserId = admin.Id, UserDisplayName = admin.DisplayName, Role = ProjectMemberRole.Member });
        var claim = new ExpenseClaim { ClaimNo = $"EXP-TRANS-{Guid.NewGuid():N}", SubmitterId = admin.Id, SubmitterDisplayName = admin.DisplayName, CompanyEntity = company, Title = "Transport claim", ClaimCurrency = "CNY" };
        db.AddRange(project, claim); await db.SaveChangesAsync();
        return (claim.Id, costObject.Id, admin.Id);
    }

    [TestMethod]
    public async Task ProjectPurchaseBindsEnabledDynamicFieldAcrossExpiredIndexGap()
    {
        Guid claimId;
        long expiredDefinitionId;
        long currentDefinitionId;
        int costObjectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Dynamic Binding Company", EntityCode = $"DBC-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"DBC-C-{Guid.NewGuid():N}", LegalName = "Dynamic Binding Customer" };
            var project = new Project { Code = $"DBC-P-{Random.Shared.Next(1000, 9999)}", Name = "Dynamic Binding Project", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var costObject = new CostObject { Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project, CompanyEntity = company, Project = project };
            project.CostObject = costObject;
            project.Members.Add(new ProjectMember { UserId = admin.Id, UserDisplayName = admin.DisplayName, Role = ProjectMemberRole.Member });
            var claim = new ExpenseClaim { ClaimNo = $"EXP-DYNAMIC-{Guid.NewGuid():N}", SubmitterId = admin.Id, SubmitterDisplayName = admin.DisplayName, CompanyEntity = company, Title = "Dynamic binding claim", ClaimCurrency = "CNY" };
            var expired = new ExpenseDetailDefinition { CompanyEntity = company, CategoryCode = ExpenseCategoryCodes.ProjectPurchase, Key = "EXPIRED_REF", DisplayName = "Expired ref", DataType = ExpenseFieldDataType.Text, MaxLength = 20, EffectiveFrom = new DateTime(2025, 1, 1), EffectiveTo = new DateTime(2025, 12, 31), IsActive = false };
            var current = new ExpenseDetailDefinition { CompanyEntity = company, CategoryCode = ExpenseCategoryCodes.ProjectPurchase, Key = "CURRENT_REF", DisplayName = "Current ref", DataType = ExpenseFieldDataType.Text, MaxLength = 20, IsRequired = true, EffectiveFrom = new DateTime(2026, 1, 1) };
            db.AddRange(project, claim, expired, current); await db.SaveChangesAsync();
            claimId = claim.Id;
            expiredDefinitionId = expired.Id;
            currentDefinitionId = current.Id;
            costObjectId = costObject.Id;
        }

        using (var actionScope = Server.Services.CreateScope())
        {
            var httpContext = new DefaultHttpContext { RequestServices = actionScope.ServiceProvider };
            httpContext.Request.Method = HttpMethods.Post;
            httpContext.Request.ContentType = "application/x-www-form-urlencoded";
            httpContext.Features.Set<IFormFeature>(new FormFeature(new FormCollection(new Dictionary<string, StringValues>
            {
                ["ExpenseDate"] = "2026-09-01", ["CategoryCode"] = ExpenseCategoryCodes.ProjectPurchase,
                ["Description"] = "Indexed dynamic value", ["OriginalAmount"] = "25", ["OriginalCurrency"] = "CNY",
                ["ExchangeRate"] = "1", ["ReimbursableAmount"] = "25", ["PaymentSource"] = ExpensePaymentSourceCodes.EmployeePersonalAdvance, ["CostObjectId"] = costObjectId.ToString(),
                ["DynamicFields.index"] = "1", ["DynamicFields[1].DefinitionId"] = currentDefinitionId.ToString(),
                ["DynamicFields[1].Value"] = "CURRENT-VALUE"
            })));
            var controller = new ExpenseClaimsController(actionScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>(), actionScope.ServiceProvider.GetRequiredService<UserManager<User>>(), actionScope.ServiceProvider.GetRequiredService<IAuthorizationService>(), actionScope.ServiceProvider.GetRequiredService<ExpenseClaimService>(), actionScope.ServiceProvider.GetRequiredService<ExpenseNoInvoiceService>(), actionScope.ServiceProvider.GetRequiredService<AttachmentService>(), actionScope.ServiceProvider.GetRequiredService<StorageService>(), actionScope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService>(), actionScope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Services.Approvals.ApprovalCountService>(), actionScope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Localization.FinanceUiLocalizer>())
            {
                ControllerContext = new ControllerContext(new ActionContext(httpContext, new RouteData(), new ControllerActionDescriptor(), new ModelStateDictionary()))
            };
            Assert.IsTrue(new FormValueProvider(BindingSource.Form, httpContext.Request.Form, CultureInfo.InvariantCulture).ContainsPrefix("DynamicFields"));
            var bound = new AddExpenseItemViewModel();
            await controller.TryUpdateModelAsync(bound, prefix: string.Empty, valueProvider: new FormValueProvider(BindingSource.Form, httpContext.Request.Form, CultureInfo.InvariantCulture));
            Assert.IsFalse(controller.ModelState.Values.SelectMany(value => value.Errors).Any(), string.Join("; ", controller.ModelState.SelectMany(value => value.Value?.Errors ?? []).Select(value => value.ErrorMessage)) + " Keys: " + string.Join(',', controller.ModelState.Keys));
            Assert.HasCount(1, bound.DynamicFields);
            Assert.AreEqual(currentDefinitionId, bound.DynamicFields[0].DefinitionId);

            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, (await actionScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().Users.SingleAsync(user => user.UserName == "admin")).Id)], "test"));
            var result = await controller.AddItem(claimId, bound);
            Assert.IsInstanceOfType<RedirectToActionResult>(result);
        }

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var detail = await verifyDb.ExpenseDetailValues.Include(value => value.Definition)
            .SingleAsync(value => value.ExpenseItem!.ExpenseClaimId == claimId);
        Assert.AreEqual(currentDefinitionId, detail.DefinitionId);
        Assert.AreEqual("CURRENT-VALUE", detail.TextValue);
        Assert.AreNotEqual(expiredDefinitionId, detail.DefinitionId);
    }

    [TestMethod]
    public async Task FinanceAndPaymentPermissionsCannotReadDraftClaim()
    {
        Guid claimId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var claim = new ExpenseClaim
            {
                ClaimNo = $"EXP-2026-{Random.Shared.Next(1000, 9999)}",
                SubmitterId = admin.Id,
                SubmitterDisplayName = admin.DisplayName,
                Title = "Draft hidden from finance"
            };
            db.ExpenseClaims.Add(claim);
            await db.SaveChangesAsync();
            claimId = claim.Id;
        }

        var financeEmail = $"finance-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        using (var scope = Server.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var finance = new User { UserName = financeEmail.Split('@')[0], Email = financeEmail, DisplayName = "Finance Reader", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await userManager.CreateAsync(finance, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.AddRange(
                new IdentityUserClaim<string> { UserId = finance.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanApproveReimbursement },
                new IdentityUserClaim<string> { UserId = finance.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecutePayments });
            await db.SaveChangesAsync();
        }
        await LoginAsAsync(financeEmail, password);
        var response = await Http.GetAsync($"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task UnrelatedUserCannotViewExpenseClaim()
    {
        Guid claimId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var claim = new ExpenseClaim
            {
                ClaimNo = $"EXP-2026-{Random.Shared.Next(1000, 9999)}",
                SubmitterId = admin.Id,
                SubmitterDisplayName = admin.DisplayName,
                Title = "Private expense claim"
            };
            db.ExpenseClaims.Add(claim);
            await db.SaveChangesAsync();
            claimId = claim.Id;
        }

        await RegisterAndLoginAsync();
        var response = await Http.GetAsync($"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }
}
