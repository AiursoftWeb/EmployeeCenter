namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PaymentHistoryTests : TestBase
{
    private readonly DateTime _day = new(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc);

    private async Task SeedHistory()
    {
        var (email, _) = await RegisterAndLoginAsync();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var actor = await db.Users.SingleAsync(u => u.Email == email);
        var company = new CompanyEntity { CompanyName = "History company", EntityCode = "HISTORY" };
        var supplier = new Supplier { Code = "HISTORY", LegalName = "History supplier" };
        var order = new PurchaseOrder { OrderNo = "PO-HISTORY", Currency = "CNY", BuyerCompanyEntity = company, Supplier = supplier, RequestedById = actor.Id, RequestedByDisplayName = "History actor" };
        var acceptance = new DeliveryAcceptance { AcceptanceNo = "DA-HISTORY", PurchaseOrder = order, Currency = "CNY", Amount = 100 };
        var payable = new Payable { BuyerCompanyEntity = company, Supplier = supplier, DeliveryAcceptance = acceptance, Currency = "CNY", OriginalAmount = 100 };
        db.Add(payable);
        foreach (var state in Enum.GetValues<PaymentBusinessStatus>())
        {
            var payment = new Payment
            {
                PaymentNo = $"PM-HISTORY-{(int)state:D2}", CompanyEntity = company, Currency = "CNY", Amount = 100,
                RequestedById = actor.Id, PayeeDisplayName = "History recipient", BusinessStatus = state,
                ApprovalStatus = state == PaymentBusinessStatus.Paid ? PaymentApprovalStatus.Approved : PaymentApprovalStatus.Pending,
                ExecutionStatus = state == PaymentBusinessStatus.Paid ? PaymentExecutionStatus.Paid : PaymentExecutionStatus.NotStarted,
                CreationTime = _day.AddHours(23).AddMinutes(59).AddTicks((int)state),
                RecipientBankAccountSnapshot = "SECRET-ACCOUNT-NOT-SEARCHABLE"
            };
            if (state == PaymentBusinessStatus.Paid)
            {
                payment.Supplier = supplier; payment.Purpose = PaymentPurpose.PayableSettlement;
                payment.Settlements.Add(new PaymentSettlement { Payable = payable, Amount = 100 });
            }
            db.Add(payment);
        }
        db.Add(new Payment { PaymentNo = "PM-HISTORY-NEXT-DAY", CompanyEntity = company, Currency = "CNY", Amount = 100, RequestedById = actor.Id, CreationTime = _day.AddDays(1) });
        db.Add(new Payment { PaymentNo = "PM-HISTORY-OUTSIDER", CompanyEntity = company, Currency = "CNY", Amount = 100, PayeeDisplayName = "Outside secret", BusinessStatus = PaymentBusinessStatus.Paid });
        await db.SaveChangesAsync();
    }

    private async Task<string> Get(string query)
    {
        var response = await Http.GetAsync("/Payments/Index?tab=history&" + query);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static string Rows(string html) => html[(html.IndexOf("<tbody>", html.IndexOf("payment-history", StringComparison.Ordinal), StringComparison.Ordinal))..];

    [TestMethod]
    public async Task DefaultAndInvalidTabsRenderOnlyOwnContinuationTasksAndPreserveHistoryLinks()
    {
        await SeedHistory();
        foreach (var suffix in new[] { "", "?tab=invalid&keyword=HISTORY&pageSize=2&page=3", "?tab=tasks&businessStatus=Paid" })
        {
            var response = await Http.GetAsync("/Payments/Index" + suffix);
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains("PM-HISTORY-00", html);
            Assert.Contains("PM-HISTORY-05", html);
            Assert.DoesNotContain("PM-HISTORY-01", html);
            Assert.DoesNotContain("PM-HISTORY-04", html);
            Assert.DoesNotContain("id=\"keyword\"", html);
            Assert.DoesNotContain("付款历史分页", html);
            Assert.Contains("tab=history", html);
        }
        var history = await Get("keyword=HISTORY&pageSize=2&page=2");
        Assert.Contains("name=\"tab\" value=\"history\"", history);
        Assert.Contains("tab=tasks", history);
        Assert.Contains("tab=history", history);
        Assert.Contains("keyword=HISTORY", history);
        Assert.Contains("page=3", history);
        Assert.DoesNotContain("id=\"payment-tasks\"", history);
    }

    [TestMethod]
    public async Task DefaultTasksUseAssignedManagerFinancePolicyAndCashierCanonicalQueries()
    {
        var (email, password) = await RegisterAndLoginAsync();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(u => u.Email == email);
            var other = new User { UserName = "task-other", DisplayName = "Other", AvatarRelativePath = User.DefaultAvatarPath };
            db.Users.Add(other);
            var company = new CompanyEntity { CompanyName = "Tasks", EntityCode = "TASKS" };
            Payment New(string number, PaymentBusinessStatus state) => new() { PaymentNo = number, CompanyEntity = company,
                RequestedById = other.Id, PayeeDisplayName = "Task payee", Amount = 123, Currency = "CNY", BusinessStatus = state };
            var manager = New("PM-MANAGER-TASK", PaymentBusinessStatus.Approval);
            manager.ApprovalTasks.Add(new PaymentApprovalTask { StepType = PaymentApprovalStepType.ProjectManager,
                AssigneeUserId = actor.Id, Status = PaymentApprovalTaskStatus.Pending });
            var finance = New("PM-FINANCE-TASK", PaymentBusinessStatus.Approval);
            finance.ApprovalTasks.Add(new PaymentApprovalTask { StepType = PaymentApprovalStepType.Finance,
                RequiredPermission = Aiursoft.EmployeeCenter.Authorization.AppPermissionNames.CanApprovePayments, Status = PaymentApprovalTaskStatus.Pending });
            var wrongPolicy = New("PM-WRONG-POLICY", PaymentBusinessStatus.Approval);
            wrongPolicy.ApprovalTasks.Add(new PaymentApprovalTask { StepType = PaymentApprovalStepType.Finance,
                RequiredPermission = "Wrong", Status = PaymentApprovalTaskStatus.Pending });
            var execute = New("PM-EXECUTE-TASK", PaymentBusinessStatus.Approved);
            execute.ExecutionStatus = PaymentExecutionStatus.Pending;
            db.AddRange(manager, finance, wrongPolicy, execute);
            await db.SaveChangesAsync();
        }
        async Task<string> Tasks() => WebUtility.HtmlDecode(await (await Http.GetAsync("/Payments/Index")).Content.ReadAsStringAsync());
        var html = await Tasks();
        Assert.Contains("PM-MANAGER-TASK", html);
        Assert.DoesNotContain("PM-FINANCE-TASK", html);
        Assert.DoesNotContain("PM-EXECUTE-TASK", html);
        using (var scope = Server!.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var actor = (await users.FindByEmailAsync(email))!;
            foreach (var permission in new[] { "CanApprovePayments", "CanExecutePayments" })
                Assert.IsTrue((await users.AddClaimAsync(actor, new Claim(Aiursoft.EmployeeCenter.Authorization.AppPermissions.Type, permission))).Succeeded);
        }
        await LoginAsAsync(email, password);
        html = await Tasks();
        Assert.Contains("PM-MANAGER-TASK", html);
        Assert.Contains("PM-FINANCE-TASK", html);
        Assert.Contains("PM-EXECUTE-TASK", html);
        Assert.DoesNotContain("PM-WRONG-POLICY", html);
        Assert.Contains("CNY 123.00", html);
        Assert.Contains("审批付款", html);
        Assert.Contains("执行付款", html);
        Assert.DoesNotContain("id=\"keyword\"", html);
    }

    [TestMethod]
    public async Task KeywordSearchFindsPaymentPayeeSupplierAndLinkedOrderWithoutBankLeaks()
    {
        await SeedHistory();
        foreach (var keyword in new[] { "PM-HISTORY-04", "History recipient", "History supplier", "PO-HISTORY" })
        {
            var html = await Get("keyword=" + Uri.EscapeDataString(keyword));
            Assert.Contains("PM-HISTORY-04", Rows(html));
            Assert.Contains("DA-HISTORY", html);
            Assert.Contains("供应商应付付款", html);
            Assert.Contains("查看详情", html);
            Assert.DoesNotContain("SECRET-ACCOUNT-NOT-SEARCHABLE", Rows(html));
            Assert.DoesNotContain("PM-HISTORY-OUTSIDER", html);
        }
        Assert.DoesNotContain("data-payment-id", await Get("keyword=SECRET-ACCOUNT-NOT-SEARCHABLE"));
    }

    [TestMethod]
    public async Task StatusAndCreationDatesIncludeWholeUpperDayAndAllHistoricalStates()
    {
        await SeedHistory();
        var html = await Get("dateFrom=2026-10-12&dateTo=2026-10-12");
        foreach (var state in Enum.GetValues<PaymentBusinessStatus>()) Assert.Contains($"PM-HISTORY-{(int)state:D2}", html);
        Assert.DoesNotContain("PM-HISTORY-NEXT-DAY", html);
        html = await Get("businessStatus=Paid&approvalStatus=Approved&executionStatus=Paid");
        Assert.Contains("PM-HISTORY-04", html);
        Assert.DoesNotContain("PM-HISTORY-00", html);
        Assert.Contains("已付款 / 已批准 / 已付款", html);
        html = await Get("dateFrom=2026-10-13&dateTo=2026-10-12");
        Assert.Contains("创建日期开始不能晚于结束日期", html);
        Assert.DoesNotContain("data-payment-id", html);
        Assert.Contains("请输入有效的创建日期", await Get("dateFrom=bad-date"));
    }

    [TestMethod]
    public async Task PaginationIsStableClampedAndPreservesAllFilters()
    {
        await SeedHistory();
        var query = "keyword=HISTORY&dateFrom=2026-10-12&dateTo=2026-10-12&approvalStatus=Pending&executionStatus=NotStarted&pageSize=2";
        var html = await Get(query);
        Assert.Contains("PM-HISTORY-09", html);
        Assert.Contains("PM-HISTORY-08", html);
        Assert.DoesNotContain("PM-HISTORY-07", html);
        Assert.Contains("keyword=HISTORY", html);
        Assert.Contains("dateFrom=2026-10-12", html);
        Assert.Contains("dateTo=2026-10-12", html);
        Assert.Contains("approvalStatus=Pending", html);
        Assert.Contains("executionStatus=NotStarted", html);
        Assert.Contains("pageSize=2", html);
        Assert.Contains("page=2", html);
        Assert.AreEqual(Rows(html), Rows(await Get(query)));
        html = await Get(query + "&page=999999");
        Assert.Contains("PM-HISTORY-00", html);
        Assert.DoesNotContain("下一页", html);
        html = await Get("pageSize=999999&page=-1");
        Assert.Contains("value=\"100\"", html);
        Assert.Contains("PM-HISTORY-00", html);
    }

    [TestMethod]
    public async Task SqliteTranslatesHistorySearchAndPagedRelatedReferences()
    {
        var (email, _) = await RegisterAndLoginAsync();
        using var scope = Server!.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var actor = (await users.FindByEmailAsync(email))!;
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var db = new Aiursoft.EmployeeCenter.Sqlite.SqliteContext(
            new DbContextOptionsBuilder<Aiursoft.EmployeeCenter.Sqlite.SqliteContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new User { Id = actor.Id, UserName = "sqlite-history", DisplayName = "SQLite actor", AvatarRelativePath = User.DefaultAvatarPath });
        var company = new CompanyEntity { CompanyName = "SQLite history", EntityCode = "SQL-HISTORY" };
        var supplier = new Supplier { Code = "SQL-HISTORY", LegalName = "SQLite supplier" };
        var order = new PurchaseOrder { OrderNo = "PO-SQL-HISTORY", Currency = "CNY", BuyerCompanyEntity = company, Supplier = supplier, RequestedById = actor.Id, RequestedByDisplayName = "SQLite actor" };
        var payable = new Payable { BuyerCompanyEntity = company, Supplier = supplier, Currency = "CNY", OriginalAmount = 100,
            DeliveryAcceptance = new DeliveryAcceptance { AcceptanceNo = "DA-SQL-HISTORY", PurchaseOrder = order, Currency = "CNY", Amount = 100 } };
        var payment = new Payment { PaymentNo = "PM-SQL-HISTORY", CompanyEntity = company, Supplier = supplier, Currency = "CNY", Amount = 100,
            RequestedById = actor.Id, CreationTime = _day.AddHours(23), Purpose = PaymentPurpose.PayableSettlement, BusinessStatus = PaymentBusinessStatus.Paid,
            ApprovalStatus = PaymentApprovalStatus.Approved, ExecutionStatus = PaymentExecutionStatus.Paid };
        payment.Settlements.Add(new PaymentSettlement { Payable = payable, Amount = 100 });
        db.Add(payment);
        await db.SaveChangesAsync();
        var controller = ActivatorUtilities.CreateInstance<Aiursoft.EmployeeCenter.Controllers.PaymentsController>(scope.ServiceProvider,
            db, new Aiursoft.EmployeeCenter.Services.Approvals.ApprovalCountService(db, null!));
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                User = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<User>>().CreateAsync(actor)
            }
        };
        foreach (var keyword in new[] { "PM-SQL", "SQLite supplier", "PO-SQL" })
        {
            var result = (Microsoft.AspNetCore.Mvc.ViewResult)await controller.Index(new Aiursoft.EmployeeCenter.Models.PaymentViewModels.PaymentHistoryQuery
            {
                Tab = "history", Keyword = keyword, BusinessStatus = PaymentBusinessStatus.Paid, ApprovalStatus = PaymentApprovalStatus.Approved,
                ExecutionStatus = PaymentExecutionStatus.Paid, DateFrom = "2026-10-12", DateTo = "2026-10-12", PageSize = 1, Page = 999
            });
            var model = (Aiursoft.EmployeeCenter.Models.PaymentViewModels.PaymentIndexViewModel)result.Model!;
            Assert.AreEqual(1, model.TotalCount);
            Assert.AreEqual(1, model.History.Page);
            Assert.AreEqual("PO-SQL-HISTORY", model.Payments.Single().Settlements.Single().Payable!.DeliveryAcceptance!.PurchaseOrder!.OrderNo);
        }
    }

    [TestMethod]
    public async Task GetQueriesDoNotMutateOrExposeUnrelatedActorRecords()
    {
        await SeedHistory();
        string before;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            before = System.Text.Json.JsonSerializer.Serialize(await db.Payments.AsNoTracking().OrderBy(p => p.PaymentNo).ToListAsync());
        }
        await Get("keyword=HISTORY&page=2&pageSize=2");
        await Get("businessStatus=Cancelled");
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(before, System.Text.Json.JsonSerializer.Serialize(await db.Payments.AsNoTracking().OrderBy(p => p.PaymentNo).ToListAsync()));
        }
        await RegisterAndLoginAsync();
        var html = await Get("keyword=HISTORY");
        Assert.DoesNotContain("data-payment-id", html);
        Assert.DoesNotContain("Outside secret", html);
        Assert.Contains("清除筛选", html);
    }
}
