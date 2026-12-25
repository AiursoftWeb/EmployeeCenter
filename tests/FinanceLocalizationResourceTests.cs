using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class FinanceLocalizationResourceTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [TestMethod]
    public void GeneratedCatalogPassesParityAndRazorCoverageCheck()
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "python3",
            ArgumentList = { Path.Combine(RepositoryRoot, "tools", "finance_localization.py"), "check" },
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("Could not start finance localization check.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, output + Environment.NewLine + error);
        using var catalog = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot,
            "src", "Aiursoft.EmployeeCenter", "Localization", "finance-ui.catalog.json")));
        var keyCount = catalog.RootElement.GetProperty("entries").EnumerateObject().Count();
        var cultureCount = catalog.RootElement.GetProperty("cultures").GetArrayLength();
        StringAssert.Contains(output, $"{keyCount} keys, {cultureCount} cultures");
        StringAssert.Contains(output, "Reviewed-native cultures: en-GB, zh-CN, zh-HK, zh-TW");
        StringAssert.Contains(output, "English-fallback cultures:");
        StringAssert.Contains(output, "Values differing from en-GB:");
    }

    [TestMethod]
    public void PriorityCulturesResolveNativeFinanceAndEnumLabels()
    {
        var resourcesPath = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Resources", "Localization");
        var en = Read(Path.Combine(resourcesPath, "FinanceUiResource.en-GB.resx"));
        var cn = Read(Path.Combine(resourcesPath, "FinanceUiResource.zh-CN.resx"));
        var tw = Read(Path.Combine(resourcesPath, "FinanceUiResource.zh-TW.resx"));
        var hk = Read(Path.Combine(resourcesPath, "FinanceUiResource.zh-HK.resx"));

        Assert.AreEqual("Merchant cannot provide an invoice", en.GetValueOrDefault("MerchantDidNotProvide", "Merchant cannot provide an invoice"));
        Assert.AreEqual("商家无法提供发票", cn["MerchantDidNotProvide"]);
        Assert.AreEqual("商家無法提供發票", tw["MerchantDidNotProvide"]);
        Assert.AreEqual("商家無法提供發票", hk["MerchantDidNotProvide"]);
        Assert.AreEqual("依法或客观上无法开票的费用", cn["NonInvoiceableFee"]);
        Assert.AreEqual("依法或客觀上無法開立發票的費用", tw["NonInvoiceableFee"]);
        Assert.AreEqual("项目财务", cn["Project Finance"]);
        Assert.AreEqual("項目財務", hk["Project Finance"]);
        Assert.AreEqual("销售方／收款方", cn["Seller / Payee"]);
        Assert.AreEqual("銷售方／收款方", tw["Seller / Payee"]);
        Assert.AreEqual("銷售方／收款方", hk["Seller / Payee"]);
        Assert.AreEqual("业务性质", cn["Business Nature"]);
        Assert.AreEqual("業務性質", tw["Business Nature"]);
        Assert.AreEqual("用餐地点", cn["Dining location"]);
        Assert.AreEqual("用餐地點", hk["Dining location"]);
        Assert.AreEqual("Add Project Reimbursement Expense Item", en["Add Project Reimbursement Expense Item"]);
        Assert.AreEqual("添加项目报销费用明细", cn["Add Project Reimbursement Expense Item"]);
        Assert.AreEqual("新增專案報銷費用明細", tw["Add Project Reimbursement Expense Item"]);
        Assert.AreEqual("新增專案報銷費用明細", hk["Add Project Reimbursement Expense Item"]);
        Assert.AreEqual("Add", en["Add Project Reimbursement Expense Item Action"]);
        Assert.AreEqual("添加", cn["Add Project Reimbursement Expense Item Action"]);
        Assert.AreEqual("新增", tw["Add Project Reimbursement Expense Item Action"]);
        Assert.AreEqual("新增", hk["Add Project Reimbursement Expense Item Action"]);
        Assert.AreEqual("Historical route / toll station", en["Historical route / toll station"]);
        Assert.AreEqual("历史路线／收费站", cn["Historical route / toll station"]);
        Assert.AreEqual("歷史路線／收費站", tw["Historical route / toll station"]);
        Assert.AreEqual("歷史路線／收費站", hk["Historical route / toll station"]);
        Assert.AreEqual("自动票据核验已退回此报销单", cn["Automatic invoice validation returned this claim"]);
        Assert.AreEqual("請逐項更正以下問題後，再重新提交整張報銷單。", tw["Correct each item below, then submit the whole claim again."]);
        Assert.AreEqual("发票金额合计与费用金额不一致", cn["Invoice total does not match expense amount"]);
        Assert.AreEqual("請僅保留一份有效發票檔案並刪除重複檔案。", hk["Keep one valid invoice file only and remove the duplicate."]);
        Assert.AreEqual("该发票仍归属于另一条活动费用明细。请先在原费用明细解除关联，再重试。", cn["This invoice is still assigned to another active expense item. Unlink it there before retrying."]);
        Assert.AreEqual("OCR 已确认发票", cn["OCR-confirmed invoices"]);
        Assert.AreEqual("税务处理", cn["Tax treatment"]);
        Assert.AreEqual("未識別", tw["Not recognized"]);
        Assert.AreEqual("每公里费率", cn["Rate Per Km"]);
        Assert.AreEqual("每公里費率", tw["Rate Per Km"]);
        Assert.AreEqual("每公里費率", hk["Rate Per Km"]);
        Assert.AreEqual("已完成节点属于历史记录，只读。", cn["Completed nodes are historical and read-only."]);
        Assert.AreEqual("删除节点", cn["Delete node"]);
    }

    [TestMethod]
    public void NodePlannedShareResourcesExplainPlanningWithoutPromisingProgressOrFinancialAllocation()
    {
        var resourcesPath = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Resources", "Localization");
        const string meaning = "Planned share is this node's share of the overall project work. It is not the node's completion percentage and does not allocate budget or payments.";
        const string completion = "Allocating 100% means the plan is fully distributed, not that the project is complete. Overall completion is not calculated automatically.";
        foreach (var culture in new[] { "en-GB", "zh-CN", "zh-TW", "zh-HK" })
        {
            var resources = Read(Path.Combine(resourcesPath, $"FinanceUiResource.{culture}.resx"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(resources["Node planned share (%)"]));
            Assert.IsFalse(string.IsNullOrWhiteSpace(resources[meaning]));
            Assert.IsFalse(string.IsNullOrWhiteSpace(resources[completion]));
            if (culture != "en-GB")
            {
                Assert.AreNotEqual("Node planned share (%)", resources["Node planned share (%)"]);
                Assert.AreNotEqual(meaning, resources[meaning]);
                Assert.AreNotEqual(completion, resources[completion]);
            }
        }
        var cn = Read(Path.Combine(resourcesPath, "FinanceUiResource.zh-CN.resx"));
        Assert.AreEqual("节点计划占比（%）", cn["Node planned share (%)"]);
        Assert.AreEqual("已分配计划占比", cn["Allocated planned share"]);
        Assert.AreEqual("剩余计划占比", cn["Remaining planned share"]);
        StringAssert.Contains(cn[meaning], "不是节点当前完成率");
        StringAssert.Contains(cn[meaning], "不用于分配预算或付款");
        StringAssert.Contains(cn[completion], "不代表项目已完成");
        StringAssert.Contains(cn[completion], "不会自动计算项目整体完成率");
    }

    [TestMethod]
    public void EveryNavigationLabelHasResourcesInAllSupportedCultures()
    {
        var controllerPath = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Controllers");
        var navigationKeys = Directory.EnumerateFiles(controllerPath, "*.cs")
            .Select(File.ReadAllText)
            .SelectMany(source => Regex.Matches(source, @"\[(?:[\w.]+\.)?RenderInNavBar\((.*?)\)\]", RegexOptions.Singleline)
                .Select(match => match.Groups[1].Value))
            .SelectMany(block => Regex.Matches(block, "(?:NavGroupName|CascadedLinksGroupName|LinkText)\\s*=\\s*\"([^\"]+)\"")
                .Select(match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var resourcesPath = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Resources", "Services");
        var resourceFiles = Directory.EnumerateFiles(resourcesPath, "ViewModelArgsInjector.*.resx").ToList();

        Assert.IsNotEmpty(navigationKeys);
        Assert.HasCount(27, resourceFiles);
        foreach (var resourceFile in resourceFiles)
        {
            var resources = Read(resourceFile);
            var missing = navigationKeys.Where(key => !resources.ContainsKey(key)).OrderBy(key => key).ToList();
            Assert.IsEmpty(missing, $"{Path.GetFileName(resourceFile)} misses: {string.Join(", ", missing)}");
        }

        var chinese = Read(Path.Combine(resourcesPath, "ViewModelArgsInjector.zh-CN.resx"));
        Assert.AreEqual("我的费用报销", chinese["My Expense Claims"]);
        Assert.AreEqual("费用审批待办", chinese["Expense Approval Inbox"]);
        Assert.AreEqual("应付款", chinese["Payables"]);
        Assert.AreEqual("项目客户", chinese["Project Customers"]);
    }

    [TestMethod]
    public void ProjectBillingNavigationUsesSupportedIcon()
    {
        var controllerPath = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Controllers");
        var projectBillingBlocks = Directory.EnumerateFiles(controllerPath, "*.cs")
            .Select(File.ReadAllText)
            .SelectMany(source => Regex.Matches(source, @"\[(?:[\w.]+\.)?RenderInNavBar\((.*?)\)\]", RegexOptions.Singleline)
                .Select(match => match.Groups[1].Value))
            .Where(block => block.Contains("CascadedLinksGroupName = \"Project Billing\"", StringComparison.Ordinal))
            .ToList();

        Assert.HasCount(6, projectBillingBlocks);
        Assert.IsTrue(projectBillingBlocks.All(block =>
            block.Contains("CascadedLinksIcon = \"file-text\"", StringComparison.Ordinal)));
        Assert.IsFalse(projectBillingBlocks.Any(block =>
            block.Contains("CascadedLinksIcon = \"file-invoice\"", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ProjectNodePolicyDynamicKeysHaveCompleteReviewedChineseCoverage()
    {
        var resourcesPath = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Resources", "Localization");
        var cn = Read(Path.Combine(resourcesPath, "FinanceUiResource.zh-CN.resx"));
        var expected = new Dictionary<string, string>
        {
            ["Completed nodes are historical and read-only."] = "已完成节点属于历史记录，只读。",
            ["Nodes on closed or cancelled projects are read-only."] = "已关闭或已取消项目中的节点只读。",
            ["No invoice plan references this node."] = "没有开票计划引用此节点。",
            ["Structure locked by active contract or invoice activity"] = "结构已被有效合同或开票活动锁定",
            ["Referenced by draft invoice plan"] = "已被开票计划草稿引用",
            ["Delete node"] = "删除节点"
        };
        foreach (var (key, value) in expected)
        {
            Assert.AreEqual(value, cn[key]);
            Assert.AreNotEqual(key, cn[key]);
        }
    }

    private static Dictionary<string, string> Read(string path) => XDocument.Load(path).Root!
        .Elements("data")
        .ToDictionary(element => element.Attribute("name")!.Value, element => element.Element("value")!.Value);

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null && !File.Exists(Path.Combine(current.FullName, "Aiursoft.EmployeeCenter.sln"))) current = current.Parent;
        return current?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
