using System.Net;
using System.Net.Http.Headers;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Expenses;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class NoInvoiceReviewFlowTests : TestBase
{
    [TestMethod]
    [DataRow("en-GB")]
    [DataRow("zh-CN")]
    [DataRow("zh-TW")]
    [DataRow("zh-HK")]
    public async Task HistoricalExceptionsAreReadOnlyAndEveryForgedActionIsGone(string culture)
    {
        var (claimId, exceptionId, version, taskId) = await CreateClaimAsync();
        await LoginAsAdmin();
        Http.DefaultRequestHeaders.AcceptLanguage.Clear();
        Http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue(culture));
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var legacy = (await db.ExpenseNoInvoiceExceptions.FindAsync(exceptionId))!;
            legacy.Status = NoInvoiceExceptionStatus.Approved;
            legacy.ReviewComment = "Historical approval remains unchanged";
            var claim = (await db.ExpenseClaims.FindAsync(claimId))!;
            claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Compliant;
            await db.SaveChangesAsync();
        }
        var page = WebUtility.HtmlDecode(await Http.GetStringAsync($"/ExpenseClaims/Details/{claimId}"));
        Assert.IsFalse(page.Contains("RequestNoInvoice", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("ReviewNoInvoice", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("name=\"ReasonCode\"", StringComparison.Ordinal));
        StringAssert.Contains(page, culture == "en-GB" ? "Historical no-invoice record" : culture == "zh-CN" ? "历史无票记录" : "歷史無票紀錄");
        StringAssert.Contains(page, culture == "en-GB" ? "Insufficient invoice coverage" : culture == "zh-CN" ? "发票覆盖金额不足" : "發票覆蓋金額不足");
        StringAssert.Contains(page, "Historical approval remains unchanged");
        foreach (var action in new[] { "Approved", "Returned", "Rejected", "999" })
        foreach (var target in new[] { claimId, Guid.NewGuid() })
        {
            var response = await PostForm($"/ExpenseClaims/ReviewNoInvoice/{target}", new Dictionary<string, string>
            {
                ["ExceptionId"] = exceptionId.ToString(), ["Version"] = version.ToString(),
                ["Action"] = action, ["Comment"] = "Forged"
            }, "/");
            Assert.AreEqual(HttpStatusCode.Gone, response.StatusCode);
            StringAssert.Contains(await response.Content.ReadAsStringAsync(), culture == "en-GB" ? "Invoices are mandatory" : culture == "zh-CN" ? "没有发票不得报销" : "沒有發票不得報銷");
        }
        var request = await PostForm($"/ExpenseClaims/RequestNoInvoice/{claimId}", new Dictionary<string, string>(), "/");
        Assert.AreEqual(HttpStatusCode.Gone, request.StatusCode);
        using var verify = Server!.Services.CreateScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(NoInvoiceExceptionStatus.Approved, (await verifyDb.ExpenseNoInvoiceExceptions.FindAsync(exceptionId))!.Status);
        Assert.AreEqual(ExpenseInvoiceComplianceStatus.Compliant, (await verifyDb.ExpenseClaims.FindAsync(claimId))!.InvoiceComplianceStatus);
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending, (await verifyDb.ExpenseApprovalTasks.FindAsync(taskId))!.Status);
        Assert.IsFalse(await verifyDb.AuditEntries.AnyAsync(entry => entry.TargetType == "ExpenseNoInvoiceException" && entry.TargetId == exceptionId.ToString()));
    }

    [TestMethod]
    public async Task DisabledEndpointsRetainPermissionAndAntiForgeryProtection()
    {
        var (claimId, _, _, _) = await CreateClaimAsync();
        await RegisterAndLoginAsync();
        foreach (var action in new[] { "ReviewNoInvoice", "RequestNoInvoice" })
        {
            var response = await PostForm($"/ExpenseClaims/{action}/{claimId}", new Dictionary<string, string>(), "/");
            Assert.IsTrue(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Found);
            if (response.StatusCode == HttpStatusCode.Found)
                Assert.AreEqual("/Error/Code403", new Uri(Http.BaseAddress!, response.Headers.Location!).AbsolutePath);
        }
        await LoginAsAdmin();
        foreach (var action in new[] { "ReviewNoInvoice", "RequestNoInvoice" })
        {
            var response = await PostForm($"/ExpenseClaims/{action}/{claimId}", new Dictionary<string, string>(), includeToken: false);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [TestMethod]
    [DataRow(ExpenseApprovalTaskStatus.Returned)]
    [DataRow(ExpenseApprovalTaskStatus.Rejected)]
    public async Task OldUncoveredPendingClaimCanStillBeReturnedOrRejected(ExpenseApprovalTaskStatus action)
    {
        var (claimId, exceptionId, _, taskId) = await CreateClaimAsync();
        await LoginAsAdmin();
        Http.DefaultRequestHeaders.AcceptLanguage.Clear();
        Http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("zh-CN"));
        var approval = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
        {
            ["TaskId"] = taskId.ToString(), ["Action"] = "Approved", ["Comment"] = "Must fail"
        }, $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.BadRequest, approval.StatusCode);
        StringAssert.Contains(await approval.Content.ReadAsStringAsync(), ExpenseInvoiceCompliance.RequiredMessage);
        var correction = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
        {
            ["TaskId"] = taskId.ToString(), ["Action"] = action.ToString(), ["Comment"] = "Invoice required"
        }, $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.Found, correction.StatusCode);
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(action == ExpenseApprovalTaskStatus.Returned ? ExpenseClaimBusinessStatus.Returned : ExpenseClaimBusinessStatus.Rejected,
            (await db.ExpenseClaims.FindAsync(claimId))!.BusinessStatus);
        Assert.AreEqual(NoInvoiceExceptionStatus.Pending, (await db.ExpenseNoInvoiceExceptions.FindAsync(exceptionId))!.Status);
        Assert.IsFalse(await db.Payments.AnyAsync(payment => payment.ExpenseClaimId == claimId));
    }

    [TestMethod]
    public async Task ApplicantNeverReceivesSelfApprovalOrHistoricalExceptionControls()
    {
        var (claimId, _, _, taskId) = await CreateClaimAsync();
        await LoginAsAdmin();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var claim = (await db.ExpenseClaims.FindAsync(claimId))!;
            claim.SubmitterId = await db.Users.Where(user => user.UserName == "admin").Select(user => user.Id).SingleAsync();
            await db.SaveChangesAsync();
        }
        var page = await Http.GetStringAsync($"/ExpenseClaims/Details/{claimId}");
        Assert.IsFalse(page.Contains("action=\"/ExpenseClaims/Act\"", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("ReviewNoInvoice", StringComparison.Ordinal));
        var response = await PostForm("/ExpenseClaims/Act", new Dictionary<string, string>
        {
            ["TaskId"] = taskId.ToString(), ["Action"] = "Returned", ["Comment"] = "Self return forbidden"
        }, $"/ExpenseClaims/Details/{claimId}");
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        using var verify = Server!.Services.CreateScope();
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending,
            (await verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseApprovalTasks.FindAsync(taskId))!.Status);
    }

    [TestMethod]
    public async Task LegacyExpensePaymentExecutionReturnsLocalizedPolicyErrorWithoutMutation()
    {
        var (claimId, _, _, _) = await CreateClaimAsync();
        await LoginAsAdmin();
        Guid paymentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var claim = (await db.ExpenseClaims.FindAsync(claimId))!;
            var company = new CompanyEntity { CompanyName = "Historical payment", EntityCode = $"LEGACY-{Guid.NewGuid():N}", CanOwnProjects = true };
            claim.CompanyEntity = company;
            claim.BusinessStatus = ExpenseClaimBusinessStatus.PaymentPending;
            claim.ApprovalStatus = ExpenseApprovalStatus.Approved;
            var payment = new Payment
            {
                PaymentNo = $"PAY-{Guid.NewGuid():N}"[..25], ExpenseClaim = claim, CompanyEntity = company,
                Purpose = PaymentPurpose.ExpenseClaim, RequestedById = claim.SubmitterId, PayeeUserId = claim.SubmitterId,
                Amount = 450m, Currency = "CNY", Description = "Historical approved unpaid claim",
                BusinessStatus = PaymentBusinessStatus.Approved, ApprovalStatus = PaymentApprovalStatus.Approved, ExecutionStatus = PaymentExecutionStatus.Pending
            };
            db.Add(payment); await db.SaveChangesAsync();
            paymentId = payment.Id;
        }
        Http.DefaultRequestHeaders.AcceptLanguage.Clear();
        Http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("zh-CN"));
        var response = await PostForm($"/Payments/Execute/{paymentId}", new Dictionary<string, string>
        {
            ["sourceAccountId"] = "0", ["destinationAccountId"] = "0"
        }, "/");
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), ExpenseInvoiceCompliance.RequiredMessage);
        using var verify = Server!.Services.CreateScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var stored = (await verifyDb.Payments.FindAsync(paymentId))!;
        Assert.AreEqual(PaymentExecutionStatus.Pending, stored.ExecutionStatus);
        Assert.IsNull(stored.LedgerTransactionId);
        Assert.IsFalse(await verifyDb.AuditEntries.AnyAsync(value => value.TargetType == "Payment" && value.TargetId == paymentId.ToString()));
        Assert.IsFalse(await verifyDb.ProjectCosts.AnyAsync(value => value.SourceId == claimId.ToString()));
    }

    private async Task<(Guid claimId, long exceptionId, long version, long taskId)> CreateClaimAsync()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var submitter = new User
        {
            UserName = $"no-invoice-{Guid.NewGuid():N}", DisplayName = "Independent Submitter",
            Email = $"no-invoice-{Guid.NewGuid():N}@example.com",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        db.Users.Add(submitter);
        db.UserClaims.Add(new IdentityUserClaim<string>
        {
            UserId = submitter.Id, ClaimType = AppPermissions.Type,
            ClaimValue = AppPermissionNames.CanSubmitReimbursement
        });
        var claim = new ExpenseClaim
        {
            ClaimNo = $"EXP-NI-{Guid.NewGuid():N}"[..27], SubmitterId = submitter.Id,
            SubmitterDisplayName = submitter.DisplayName, Title = "No-invoice HTTP review",
            ClaimCurrency = "CNY", BusinessStatus = ExpenseClaimBusinessStatus.FinanceReview,
            ApprovalStatus = ExpenseApprovalStatus.Pending, SubmittedTotal = 450
        };
        var item = new ExpenseItem
        {
            ExpenseClaim = claim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Meals", Description = "Client meal", OriginalAmount = 450,
            ReimbursableAmount = 450, PaymentMethod = ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            PaidById = submitter.Id, PaidByDisplayName = submitter.DisplayName
        };
        var exception = new ExpenseNoInvoiceException
        {
            ExpenseItem = item, ReasonCode = NoInvoiceReasonCode.Emergency, Explanation = "Need supporting evidence",
            RequestedById = submitter.Id, RequestedByDisplayName = submitter.DisplayName
        };
        var task = new ExpenseApprovalTask
        {
            ExpenseClaim = claim, Attempt = 1, Sequence = 2, StepType = ExpenseApprovalStepType.Finance,
            Status = ExpenseApprovalTaskStatus.Pending, RequiredPermission = AppPermissionNames.CanApproveReimbursement
        };
        db.AddRange(claim, item, exception, task);
        await db.SaveChangesAsync();
        return (claim.Id, exception.Id, exception.Version, task.Id);
    }
}
