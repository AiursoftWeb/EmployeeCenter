using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.FileStorage;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PaymentFlowTests : TestBase
{
    [TestMethod]
    public async Task DirectPaymentCompletesApprovalBudgetLedgerAndProtectionFlow()
    {
        var requesterEmail = $"payment-requester-{Guid.NewGuid():N}@aiursoft.com";
        var managerEmail = $"payment-manager-{Guid.NewGuid():N}@aiursoft.com";
        var executorEmail = $"payment-executor-{Guid.NewGuid():N}@example.test";
        const string password = "Test-Password-123";
        string requesterId;
        int companyId;
        int costObjectId;
        int bankAccountId;
        int expenseAccountId;

        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var requester = new User
            {
                UserName = requesterEmail.Split('@')[0],
                Email = requesterEmail,
                DisplayName = "Payment Requester",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            var manager = new User
            {
                UserName = managerEmail.Split('@')[0],
                Email = managerEmail,
                DisplayName = "Payment Manager",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            Assert.IsTrue((await userManager.CreateAsync(requester, password)).Succeeded);
            Assert.IsTrue((await userManager.CreateAsync(manager, password)).Succeeded);
            requesterId = requester.Id;
            var executor = new User
            {
                UserName = executorEmail, Email = executorEmail, DisplayName = "Payment Executor",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            Assert.IsTrue((await userManager.CreateAsync(executor, password)).Succeeded);
            Assert.IsTrue((await userManager.AddClaimAsync(executor,
                new Claim(AppPermissions.Type, AppPermissionNames.CanExecutePayments))).Succeeded);

            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.AddRange(
                new IdentityUserClaim<string>
                {
                    UserId = requester.Id,
                    ClaimType = AppPermissions.Type,
                    ClaimValue = AppPermissionNames.CanCreatePayments
                },
                new IdentityUserClaim<string>
                {
                    UserId = requester.Id,
                    ClaimType = AppPermissions.Type,
                    ClaimValue = AppPermissionNames.CanApprovePayments
                });
            var company = new CompanyEntity
            {
                CompanyName = "Payment HTTP Company",
                EntityCode = $"PHC-{Guid.NewGuid():N}",
                CustomerCode = $"PHU-{Guid.NewGuid():N}",
                CanOwnProjects = true,
                CanBeCustomer = true,
                CreateLedger = true
            };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Payment HTTP Customer", CompanyEntity = company };
            var project = new Project
            {
                Code = $"PHP-{Guid.NewGuid():N}"[..20],
                Name = "Payment HTTP Project",
                Type = ProjectType.SoftwareDevelopment,
                Status = ProjectStatus.Active,
                Customer = customer,
                OwningCompanyEntity = company,
                ManagerId = manager.Id,
                Currency = "CNY"
            };
            var costObject = new CostObject
            {
                Code = project.Code,
                Name = project.Name,
                Kind = CostObjectKind.Project,
                CompanyEntity = company,
                Project = project,
                Currency = "CNY"
            };
            project.CostObject = costObject;
            project.Members.Add(new ProjectMember
            {
                UserId = requester.Id,
                UserDisplayName = requester.DisplayName,
                Role = ProjectMemberRole.Member
            });
            var bankAccount = new FinanceAccount
            {
                AccountName = "Payment HTTP Bank",
                AccountType = FinanceAccountType.Asset,
                CompanyEntity = company,
                Currency = "CNY"
            };
            var expenseAccount = new FinanceAccount
            {
                AccountName = "Payment HTTP Expense",
                AccountType = FinanceAccountType.Expense,
                CompanyEntity = company,
                Currency = "CNY"
            };
            var budget = new ProjectBudget
            {
                Project = project,
                VersionNumber = 1,
                Amount = 1000m,
                Currency = "CNY",
                Status = ProjectBudgetStatus.Active,
                CreatedById = requester.Id,
                EffectiveFrom = DateTime.UtcNow.Date
            };
            db.AddRange(project, bankAccount, expenseAccount, budget);
            await db.SaveChangesAsync();
            companyId = company.Id;
            costObjectId = costObject.Id;
            bankAccountId = bankAccount.Id;
            expenseAccountId = expenseAccount.Id;
        }

        await LoginAsAsync(requesterEmail, password);
        var create = await PostForm("/Payments/Create", new Dictionary<string, string>
        {
            ["CompanyEntityId"] = companyId.ToString(),
            ["PayeeDisplayName"] = "External Supplier",
            ["Amount"] = "400",
            ["Currency"] = "CNY",
            ["Description"] = "Project cloud service",
            ["CostObjectId"] = costObjectId.ToString()
        });
        Assert.AreEqual(HttpStatusCode.Found, create.StatusCode);

        Guid paymentId;
        long paymentVersion;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var payment = await db.Payments.SingleAsync(item =>
                item.RequestedById == requesterId && item.Description == "Project cloud service");
            paymentId = payment.Id;
            paymentVersion = payment.Version;
        }
        var submit = await PostForm($"/Payments/Submit/{paymentId}", new Dictionary<string, string>
        {
            ["version"] = paymentVersion.ToString()
        }, tokenUrl: $"/Payments/Details/{paymentId}");
        Assert.AreEqual(HttpStatusCode.Found, submit.StatusCode);

        long managerTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            managerTaskId = await db.PaymentApprovalTasks
                .Where(task => task.PaymentId == paymentId && task.StepType == PaymentApprovalStepType.ProjectManager)
                .Select(task => task.Id)
                .SingleAsync();
            Assert.AreEqual(400m, await db.ProjectBudgetCommitments
                .Where(commitment => commitment.SourceId == paymentId.ToString() && commitment.Status == BudgetCommitmentStatus.Active)
                .SumAsync(commitment => commitment.Amount));
        }

        await LoginAsAsync(managerEmail, password);
        var managerApproval = await PostForm("/Payments/Act", new Dictionary<string, string>
        {
            ["TaskId"] = managerTaskId.ToString(),
            ["Action"] = PaymentApprovalTaskStatus.Approved.ToString(),
            ["Comment"] = "Project approved"
        }, tokenUrl: $"/Payments/Details/{paymentId}");
        Assert.AreEqual(HttpStatusCode.Found, managerApproval.StatusCode);

        long financeTaskId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            financeTaskId = await db.PaymentApprovalTasks
                .Where(task => task.PaymentId == paymentId && task.StepType == PaymentApprovalStepType.Finance)
                .Select(task => task.Id)
                .SingleAsync();
        }

        await LoginAsAsync(requesterEmail, password);
        var selfApproval = await PostForm("/Payments/Act", new Dictionary<string, string>
        {
            ["TaskId"] = financeTaskId.ToString(),
            ["Action"] = PaymentApprovalTaskStatus.Approved.ToString(),
            ["Comment"] = "Attempt own approval"
        }, tokenUrl: $"/Payments/Details/{paymentId}");
        Assert.AreEqual(HttpStatusCode.BadRequest, selfApproval.StatusCode);

        await LoginAsAdmin();
        var financeApproval = await PostForm("/Payments/Act", new Dictionary<string, string>
        {
            ["TaskId"] = financeTaskId.ToString(),
            ["Action"] = PaymentApprovalTaskStatus.Approved.ToString(),
            ["Comment"] = "Finance approved"
        }, tokenUrl: $"/Payments/Details/{paymentId}");
        Assert.AreEqual(HttpStatusCode.Found, financeApproval.StatusCode);
        var executeUrl = $"/Payments/Execute/{paymentId}";
        var detailUrl = $"/Payments/Details/{paymentId}";
        var executeForm = new Dictionary<string, string>
        {
            ["sourceAccountId"] = bankAccountId.ToString(),
            ["destinationAccountId"] = expenseAccountId.ToString()
        };
        Assert.DoesNotContain(executeUrl, await Http.GetStringAsync(detailUrl));
        var denied = await PostForm(executeUrl, new(executeForm), tokenUrl: "/Payments/Create");
        Assert.AreEqual(HttpStatusCode.BadRequest, denied.StatusCode);
        Assert.Contains("must not be one of its approvers", await denied.Content.ReadAsStringAsync());
        using (var unpaid = Server.Services.CreateScope())
        {
            var pending = await unpaid.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().Payments.FindAsync(paymentId);
            Assert.AreEqual(PaymentExecutionStatus.Pending, pending?.ExecutionStatus);
            Assert.IsNull(pending?.LedgerTransactionId);
        }
        await LoginAsAsync(executorEmail, password);
        var execute = await PostForm(executeUrl, executeForm, tokenUrl: detailUrl);
        Assert.AreEqual(HttpStatusCode.Found, execute.StatusCode);

        int transactionId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var payment = await db.Payments.FindAsync(paymentId);
            Assert.AreEqual(PaymentBusinessStatus.Paid, payment?.BusinessStatus);
            Assert.AreEqual(PaymentExecutionStatus.Paid, payment?.ExecutionStatus);
            transactionId = payment!.LedgerTransactionId!.Value;
            Assert.AreEqual(ProjectCostStatus.Actual, await db.ProjectCosts
                .Where(cost => cost.SourceType == ProjectCostSourceType.DirectPayment && cost.SourceId == paymentId.ToString())
                .Select(cost => cost.Status)
                .SingleAsync());
            Assert.AreEqual(BudgetCommitmentStatus.ConvertedToActual, await db.ProjectBudgetCommitments
                .Where(commitment => commitment.SourceId == paymentId.ToString())
                .Select(commitment => commitment.Status)
                .SingleAsync());
        }

        await LoginAsAdmin();
        var edit = await PostForm("/Ledger/EditTransaction", new Dictionary<string, string>
        {
            ["EntityId"] = companyId.ToString(),
            ["TransactionId"] = transactionId.ToString(),
            ["Description"] = "Tampered payment",
            ["SourceAccountId"] = bankAccountId.ToString(),
            ["DestinationAccountId"] = expenseAccountId.ToString(),
            ["Amount"] = "1",
            ["ExchangeRate"] = "1",
            ["TransactionTime"] = DateTime.UtcNow.ToString("O")
        }, tokenUrl: $"/Ledger/EditTransaction/{transactionId}?entityId={companyId}");
        Assert.AreEqual(HttpStatusCode.Conflict, edit.StatusCode);
        var delete = await PostForm("/Ledger/DeleteTransaction", new Dictionary<string, string>
        {
            ["id"] = transactionId.ToString(),
            ["entityId"] = companyId.ToString()
        });
        Assert.AreEqual(HttpStatusCode.Conflict, delete.StatusCode);
    }

    [TestMethod]
    public async Task PaymentVoucherPreviewRequiresAuthorizationAndUsesInlinePdfDisposition()
    {
        Guid paymentId;
        var storage = GetService<StorageService>();
        const string path = "ledger-vouchers/preview-test.pdf";
        await using (var content = new MemoryStream("%PDF-1.4 preview"u8.ToArray()))
        {
            await storage.SaveFromStream(path, content, isVault: true);
        }
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Preview payment company", EntityCode = $"PVP-{Guid.NewGuid():N}" };
            var payment = new Payment
            {
                PaymentNo = $"PAY-PREVIEW-{Guid.NewGuid():N}"[..28],
                CompanyEntity = company,
                PayeeDisplayName = "Preview payee",
                Amount = 1m,
                Currency = "CNY",
                Description = "Voucher preview",
                RequestedById = admin.Id,
                BusinessStatus = PaymentBusinessStatus.Paid,
                ApprovalStatus = PaymentApprovalStatus.Approved,
                ExecutionStatus = PaymentExecutionStatus.Paid,
                PaymentVoucherPath = path
            };
            db.Payments.Add(payment);
            await db.SaveChangesAsync();
            paymentId = payment.Id;
        }

        Assert.AreEqual(HttpStatusCode.Redirect, (await Http.GetAsync($"/Payments/PreviewVoucher/{paymentId}")).StatusCode);
        await LoginAsAdmin();
        var preview = await Http.GetAsync($"/Payments/PreviewVoucher/{paymentId}");
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
        Assert.AreEqual("application/pdf", preview.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("inline;", preview.Content.Headers.ContentDisposition?.ToString() ?? string.Empty);
        Assert.IsTrue(preview.Headers.CacheControl?.NoStore);
        Assert.IsTrue(preview.Headers.CacheControl?.Private);
        var details = await Http.GetStringAsync($"/Payments/Details/{paymentId}");
        Assert.Contains($"/Payments/PreviewVoucher/{paymentId}", details);
        Assert.DoesNotContain("Open payment voucher", details);
    }

    [TestMethod]
    public async Task FinanceAndExecutorCannotReadAnotherUsersDraftPayment()
    {
        Guid paymentId;
        string paymentNo;
        var readerEmail = $"payment-reader-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var reader = new User
            {
                UserName = readerEmail.Split('@')[0],
                Email = readerEmail,
                DisplayName = "Payment Finance Reader",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            Assert.IsTrue((await userManager.CreateAsync(reader, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.AddRange(
                new IdentityUserClaim<string> { UserId = reader.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanApprovePayments },
                new IdentityUserClaim<string> { UserId = reader.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecutePayments });
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Hidden Payment Company", EntityCode = $"HPC-{Guid.NewGuid():N}" };
            var payment = new Payment
            {
                PaymentNo = $"PAY-HIDDEN-{Guid.NewGuid():N}"[..28],
                CompanyEntity = company,
                PayeeDisplayName = "Hidden Supplier",
                Amount = 10m,
                Currency = "CNY",
                Description = "Hidden draft",
                RequestedById = admin.Id
            };
            db.Payments.Add(payment);
            await db.SaveChangesAsync();
            paymentId = payment.Id;
            paymentNo = payment.PaymentNo;
        }

        await LoginAsAsync(readerEmail, password);
        var details = await Http.GetAsync($"/Payments/Details/{paymentId}");
        Assert.AreEqual(HttpStatusCode.NotFound, details.StatusCode);
        var index = await Http.GetAsync("/Payments/Index");
        Assert.AreEqual(HttpStatusCode.OK, index.StatusCode);
        Assert.DoesNotContain(paymentNo, await index.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task CreatorCannotForgePaymentAllocationToUnrelatedProject()
    {
        var creatorEmail = $"payment-outsider-{Guid.NewGuid():N}@aiursoft.com";
        const string password = "Test-Password-123";
        int companyId;
        int costObjectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var creator = new User
            {
                UserName = creatorEmail.Split('@')[0],
                Email = creatorEmail,
                DisplayName = "Payment Outsider",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            Assert.IsTrue((await userManager.CreateAsync(creator, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = creator.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanCreatePayments
            });
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Unrelated Payment Company", EntityCode = $"UPC-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"UPU-{Guid.NewGuid():N}", LegalName = "Unrelated Customer" };
            var project = new Project
            {
                Code = $"UPP-{Guid.NewGuid():N}"[..20],
                Name = "Unrelated Payment Project",
                Type = ProjectType.SoftwareDevelopment,
                Status = ProjectStatus.Active,
                Customer = customer,
                OwningCompanyEntity = company,
                ManagerId = admin.Id,
                Currency = "CNY"
            };
            var costObject = new CostObject
            {
                Code = project.Code,
                Name = project.Name,
                Kind = CostObjectKind.Project,
                CompanyEntity = company,
                Project = project,
                Currency = "CNY"
            };
            project.CostObject = costObject;
            db.Add(project);
            await db.SaveChangesAsync();
            companyId = company.Id;
            costObjectId = costObject.Id;
        }

        await LoginAsAsync(creatorEmail, password);
        var create = await PostForm("/Payments/Create", new Dictionary<string, string>
        {
            ["CompanyEntityId"] = companyId.ToString(),
            ["PayeeDisplayName"] = "Forged Supplier",
            ["Amount"] = "20",
            ["Currency"] = "CNY",
            ["Description"] = "Forged allocation",
            ["CostObjectId"] = costObjectId.ToString()
        });
        Assert.AreEqual(HttpStatusCode.OK, create.StatusCode);
        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsFalse(await verifyDb.Payments.AnyAsync(payment => payment.Description == "Forged allocation"));
    }
}
