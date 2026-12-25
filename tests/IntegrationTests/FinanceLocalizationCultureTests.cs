namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class FinanceLocalizationCultureTests : TestBase
{
    [TestMethod]
    public async Task FinancePagesRenderDifferentNativeLabelsForChineseAndEnglish()
    {
        await LoginAsAdmin();
        var routes = new[]
        {
            "/ExpenseClaims/Index", "/ExpenseClaims/Inbox", "/Billing/InvoiceApplications", "/Billing/Inbox",
            "/PurchaseOrders/Index", "/ProjectFinance/Portfolio", "/LegacyFinanceMigration/Index"
        };

        await SetCulture("zh-CN");
        foreach (var route in routes)
        {
            var response = await Http.GetAsync(route);
            response.EnsureSuccessStatusCode();
            var html = await response.Content.ReadAsStringAsync();
            StringAssert.Contains(html, "id=\"finance-ui-messages\"");
        }
        var chineseExpense = await Html("/ExpenseClaims/Index");
        StringAssert.Contains(chineseExpense, "费用报销");
        StringAssert.Contains(chineseExpense, "我的费用报销");
        StringAssert.Contains(chineseExpense, "费用审批待办");
        Assert.IsFalse(chineseExpense.Contains(">My Expense Claims<", StringComparison.Ordinal));
        Assert.IsFalse(chineseExpense.Contains(">Expense Approval Inbox<", StringComparison.Ordinal));
        Assert.IsFalse(chineseExpense.Contains("data-lucide=\"file-invoice\"", StringComparison.Ordinal));
        var chineseBilling = await Html("/Billing/Inbox");
        StringAssert.Contains(chineseBilling, "开票审批待办");
        Assert.IsFalse(chineseBilling.Contains(">Billing Approval Inbox<", StringComparison.Ordinal));
        var chineseProcurement = await Html("/PurchaseOrders/Index");
        StringAssert.Contains(chineseProcurement, "采购订单");
        var chineseFinance = await Html("/ProjectFinance/Portfolio");
        StringAssert.Contains(chineseFinance, "<h3>&#x9879;&#x76EE;&#x8D22;&#x52A1;&#x770B;&#x677F;</h3>");
        var chineseMigration = await Html("/LegacyFinanceMigration/Index");
        StringAssert.Contains(chineseMigration, "旧财务数据迁移");
        StringAssert.Contains(chineseMigration, "&#x8BD5;&#x8FD0;&#x884C;");

        await SetCulture("en-GB");
        var englishExpense = await Html("/ExpenseClaims/Index");
        StringAssert.Contains(englishExpense, "Expense Claims");
        StringAssert.Contains(englishExpense, "My Expense Claims");
        StringAssert.Contains(englishExpense, "Expense Approval Inbox");
        Assert.IsFalse(englishExpense.Contains(">我的费用报销<", StringComparison.Ordinal));
        var englishBilling = await Html("/Billing/Inbox");
        StringAssert.Contains(englishBilling, "Billing Approval Inbox");
        Assert.IsFalse(englishBilling.Contains(">开票审批待办<", StringComparison.Ordinal));
        var englishProcurement = await Html("/PurchaseOrders/Index");
        StringAssert.Contains(englishProcurement, "Purchase Orders");
        var englishFinance = await Html("/ProjectFinance/Portfolio");
        StringAssert.Contains(englishFinance, "Project Finance Dashboards");
        var englishMigration = await Html("/LegacyFinanceMigration/Index");
        StringAssert.Contains(englishMigration, "Legacy Finance Migration");
        StringAssert.Contains(englishMigration, "Dry run");
    }

    [TestMethod]
    public async Task LocalizedPageTitleAndJavaScriptConfigurationFollowCulture()
    {
        await LoginAsAdmin();
        await SetCulture("zh-CN");
        var chinese = await Html("/Payments/Create");
        StringAssert.Contains(System.Net.WebUtility.HtmlDecode(chinese), "<title>直接付款（非采购应付）");
        StringAssert.Contains(chinese, "\"confirmTitle\":");
        StringAssert.Contains(chinese, "\\u786E\\u8BA4\\u91D1\\u989D");
        StringAssert.Contains(chinese, "\"tenThousand\":");
        StringAssert.Contains(chinese, "\\u4E07");

        await SetCulture("en-GB");
        var english = await Html("/Payments/Create");
        StringAssert.Contains(english, "<title>Direct payment (not supplier payable)");
        StringAssert.Contains(english, "\"confirmTitle\":\"Confirm amount\"");
        StringAssert.Contains(english, "\"tenThousand\":\"\"");
        Assert.IsFalse(english.Contains("\"tenThousand\":\"万\"", StringComparison.Ordinal));
    }

    private async Task SetCulture(string culture)
    {
        var response = await Http.GetAsync($"/Culture/Set?culture={culture}&returnUrl=/");
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
    }

    private async Task<string> Html(string route)
    {
        var response = await Http.GetAsync(route);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }
}
