using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class BillingApprovalActionIntegrationTests : TestBase
{
    [TestMethod]
    public async Task BillingApprovalEndpointEnforcesSafeConditionalActions()
    {
        const string password = "Test-Password-123";
        var applicantEmail = $"safe-billing-applicant-{Guid.NewGuid():N}@aiursoft.com";
        var managerEmail = $"safe-billing-manager-{Guid.NewGuid():N}@aiursoft.com";
        var strangerEmail = $"safe-billing-stranger-{Guid.NewGuid():N}@aiursoft.com";
        string managerId;
        Guid forgedRejectId;
        long forgedRejectTask;
        Guid confirmedRejectId;
        long confirmedRejectTask;
        Guid blankReturnId;
        long blankReturnTask;
        Guid validReturnId;
        long validReturnTask;
        Guid approveId;
        long approveTask;
        Guid invalidId;
        long invalidTask;
        Guid selfApprovalId;
        long selfApprovalTask;

        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var applicant = NewUser(applicantEmail, "Safe Billing Applicant");
            var manager = NewUser(managerEmail, "Safe Billing Manager");
            var stranger = NewUser(strangerEmail, "Safe Billing Stranger");
            Assert.IsTrue((await userManager.CreateAsync(applicant, password)).Succeeded);
            Assert.IsTrue((await userManager.CreateAsync(manager, password)).Succeeded);
            Assert.IsTrue((await userManager.CreateAsync(stranger, password)).Succeeded);
            managerId = manager.Id;

            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var company = new CompanyEntity { CompanyName = "Safe Approval Seller", EntityCode = $"SAFE-{Guid.NewGuid():N}", CanOwnProjects = true };
            var customer = new Customer { Code = $"SAFE-{Guid.NewGuid():N}", LegalName = "Safe Approval Customer" };
            var project = new Project { Code = $"SA-{Guid.NewGuid():N}"[..20], Name = "Safe Approval Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = manager.Id };
            var contract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..20], Name = "Safe Approval Contract", Project = project, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 10000m, Status = SalesContractStatus.Active, OwnerId = manager.Id };
            db.Add(contract);
            await db.SaveChangesAsync();

            (forgedRejectId, forgedRejectTask) = AddPendingApplication(db, contract, applicant, manager, "FORGED", 100m);
            (confirmedRejectId, confirmedRejectTask) = AddPendingApplication(db, contract, applicant, manager, "REJECT", 200m);
            (blankReturnId, blankReturnTask) = AddPendingApplication(db, contract, applicant, manager, "BLANK", 300m);
            (validReturnId, validReturnTask) = AddPendingApplication(db, contract, applicant, manager, "RETURN", 400m);
            (approveId, approveTask) = AddPendingApplication(db, contract, applicant, manager, "APPROVE", 500m);
            (invalidId, invalidTask) = AddPendingApplication(db, contract, applicant, manager, "INVALID", 600m);
            (selfApprovalId, selfApprovalTask) = AddPendingFinanceApplication(db, contract, manager, "SELF", 700m);
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = manager.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanApproveInvoiceApplications
            });
            await db.SaveChangesAsync();
        }

        await LoginAsAsync(managerEmail, password);

        var details = await Http.GetAsync($"/Billing/ApplicationDetails/{forgedRejectId}");
        details.EnsureSuccessStatusCode();
        var detailsHtml = await details.Content.ReadAsStringAsync();
        StringAssert.Contains(detailsHtml, "data-billing-approval-form");
        StringAssert.Contains(detailsHtml, "data-billing-danger-zone");
        StringAssert.Contains(detailsHtml, "data-billing-summary=\"application-number\"");
        StringAssert.Contains(detailsHtml, "Safe Billing Applicant");
        StringAssert.Contains(detailsHtml, "CNY 100.00");
        StringAssert.Contains(detailsHtml, "ProjectManager");
        Assert.AreEqual(1, Regex.Matches(detailsHtml, "scripts/billing-approval-actions\\.js").Count);
        Assert.AreEqual(3, Regex.Matches(detailsHtml, "<button type=\"button\" class=\"btn btn-(success|warning|danger)\" data-billing-action=").Count);

        var forgedReject = await Act(forgedRejectId, forgedRejectTask, "Rejected", "Permanent reason");
        AssertApprovalErrorRedirect(forgedReject, forgedRejectId);
        await AssertState(forgedRejectId, forgedRejectTask, InvoiceApplicationBusinessStatus.ProjectApproval, InvoiceApprovalTaskStatus.Pending);

        var confirmedReject = await Act(confirmedRejectId, confirmedRejectTask, "Rejected", "Permanent reason", true);
        Assert.AreEqual(HttpStatusCode.Found, confirmedReject.StatusCode);
        await AssertState(confirmedRejectId, confirmedRejectTask, InvoiceApplicationBusinessStatus.Rejected, InvoiceApprovalTaskStatus.Rejected);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var audit = await db.AuditEntries.SingleAsync(item => item.TargetId == confirmedRejectId.ToString() && item.Action == "TaskRejected");
            StringAssert.Contains(audit.MetadataJson!, "\"PermanentRejectConfirmed\":true");
        }

        var blankReturn = await Act(blankReturnId, blankReturnTask, "Returned", " \n ");
        AssertApprovalErrorRedirect(blankReturn, blankReturnId);
        await AssertState(blankReturnId, blankReturnTask, InvoiceApplicationBusinessStatus.ProjectApproval, InvoiceApprovalTaskStatus.Pending);

        var validReturn = await Act(validReturnId, validReturnTask, "Returned", "Please correct the amount");
        Assert.AreEqual(HttpStatusCode.Found, validReturn.StatusCode);
        await AssertState(validReturnId, validReturnTask, InvoiceApplicationBusinessStatus.Returned, InvoiceApprovalTaskStatus.Returned);

        var approve = await Act(approveId, approveTask, "Approved", "");
        Assert.AreEqual(HttpStatusCode.Found, approve.StatusCode);
        await AssertState(approveId, approveTask, InvoiceApplicationBusinessStatus.FinanceReview, InvoiceApprovalTaskStatus.Approved);

        var stale = await Act(approveId, approveTask, "Approved", "Second click");
        AssertApprovalErrorRedirect(stale, approveId);
        await AssertState(approveId, approveTask, InvoiceApplicationBusinessStatus.FinanceReview, InvoiceApprovalTaskStatus.Approved);

        var invalid = await Act(invalidId, invalidTask, "Pending", "Not an action");
        AssertApprovalErrorRedirect(invalid, invalidId);
        await AssertState(invalidId, invalidTask, InvoiceApplicationBusinessStatus.ProjectApproval, InvoiceApprovalTaskStatus.Pending);

        var selfApproval = await Act(selfApprovalId, selfApprovalTask, "Approved", "Attempt self approval");
        AssertApprovalErrorRedirect(selfApproval, selfApprovalId);
        var selfDetails = await Http.GetAsync($"/Billing/ApplicationDetails/{selfApprovalId}");
        selfDetails.EnsureSuccessStatusCode();
        StringAssert.Contains(await selfDetails.Content.ReadAsStringAsync(), "You cannot approve your own invoice application.");
        await AssertState(selfApprovalId, selfApprovalTask, InvoiceApplicationBusinessStatus.FinanceReview, InvoiceApprovalTaskStatus.Pending);

        await LoginAsAsync(strangerEmail, password);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/Billing/ApplicationDetails/{invalidId}")).StatusCode);
        var unauthorizedAction = await PostForm("/Billing/Act", new Dictionary<string, string>
        {
            ["TaskId"] = invalidTask.ToString(), ["Action"] = "Returned", ["Comment"] = "Forged by unrelated user"
        }, tokenUrl: "/");
        Assert.AreEqual(HttpStatusCode.NotFound, unauthorizedAction.StatusCode);
        await AssertState(invalidId, invalidTask, InvoiceApplicationBusinessStatus.ProjectApproval, InvoiceApprovalTaskStatus.Pending);
    }

    private async Task<HttpResponseMessage> Act(Guid applicationId, long taskId, string action, string comment, bool permanentRejectConfirmed = false)
    {
        var form = new Dictionary<string, string>
        {
            ["TaskId"] = taskId.ToString(), ["Action"] = action, ["Comment"] = comment
        };
        if (permanentRejectConfirmed) form["PermanentRejectConfirmed"] = "true";
        return await PostForm("/Billing/Act", form, tokenUrl: "/Account/Login");
    }

    private static void AssertApprovalErrorRedirect(HttpResponseMessage response, Guid applicationId)
    {
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.AreEqual($"/Billing/ApplicationDetails/{applicationId}", response.Headers.Location?.OriginalString);
    }

    private async Task AssertState(Guid applicationId, long taskId, InvoiceApplicationBusinessStatus businessStatus, InvoiceApprovalTaskStatus taskStatus)
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(businessStatus, await db.InvoiceApplications.Where(item => item.Id == applicationId).Select(item => item.BusinessStatus).SingleAsync());
        Assert.AreEqual(taskStatus, await db.InvoiceApprovalTasks.Where(item => item.Id == taskId).Select(item => item.Status).SingleAsync());
    }

    private static (Guid ApplicationId, long TaskId) AddPendingApplication(EmployeeCenterDbContext db, SalesContract contract, User applicant, User manager, string suffix, decimal amount)
    {
        var application = new InvoiceApplication
        {
            ApplicationNo = $"IA-{suffix}-{Guid.NewGuid():N}"[..30], SalesContract = contract,
            Applicant = applicant, ApplicantId = applicant.Id, ApplicantDisplayName = applicant.DisplayName,
            RequestedAmount = amount, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date,
            BusinessStatus = InvoiceApplicationBusinessStatus.ProjectApproval,
            ApprovalStatus = InvoiceApplicationApprovalStatus.Pending, SubmittedAt = DateTime.UtcNow
        };
        var managerTask = new InvoiceApprovalTask { InvoiceApplication = application, Attempt = 1, StepType = InvoiceApprovalStepType.ProjectManager, Sequence = 1, AssigneeUserId = manager.Id, AssigneeDisplayName = manager.DisplayName, Status = InvoiceApprovalTaskStatus.Pending };
        application.ApprovalTasks.Add(managerTask);
        application.ApprovalTasks.Add(new InvoiceApprovalTask { InvoiceApplication = application, Attempt = 1, StepType = InvoiceApprovalStepType.Finance, Sequence = 2, Status = InvoiceApprovalTaskStatus.Waiting, RequiredPermission = AppPermissionNames.CanApproveInvoiceApplications });
        db.Add(application);
        return (application.Id, managerTask.Id);
    }

    private static (Guid ApplicationId, long TaskId) AddPendingFinanceApplication(
        EmployeeCenterDbContext db,
        SalesContract contract,
        User applicant,
        string suffix,
        decimal amount)
    {
        var application = new InvoiceApplication
        {
            ApplicationNo = $"IA-{suffix}-{Guid.NewGuid():N}"[..30],
            SalesContract = contract,
            Applicant = applicant,
            ApplicantId = applicant.Id,
            ApplicantDisplayName = applicant.DisplayName,
            RequestedAmount = amount,
            Currency = "CNY",
            RequestedInvoiceDate = DateTime.UtcNow.Date,
            BusinessStatus = InvoiceApplicationBusinessStatus.FinanceReview,
            ApprovalStatus = InvoiceApplicationApprovalStatus.Pending,
            SubmittedAt = DateTime.UtcNow
        };
        var financeTask = new InvoiceApprovalTask
        {
            InvoiceApplication = application,
            Attempt = 1,
            StepType = InvoiceApprovalStepType.Finance,
            Sequence = 2,
            Status = InvoiceApprovalTaskStatus.Pending,
            RequiredPermission = AppPermissionNames.CanApproveInvoiceApplications
        };
        application.ApprovalTasks.Add(financeTask);
        db.Add(application);
        return (application.Id, financeTask.Id);
    }

    private static User NewUser(string email, string displayName) => new()
    {
        UserName = email.Split('@')[0], Email = email, DisplayName = displayName, AvatarRelativePath = User.DefaultAvatarPath
    };
}
