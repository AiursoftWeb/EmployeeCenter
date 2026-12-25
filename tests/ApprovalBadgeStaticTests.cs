namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ApprovalBadgeStaticTests
{
    private static readonly string RepositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    private static readonly string AppRoot = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter");

    [TestMethod]
    public void GlobalLayoutLoadsApprovalBadgeScriptExactlyOnceAfterCoreScript()
    {
        var layout = File.ReadAllText(Path.Combine(AppRoot, "Views", "Shared", "_EmployeeCenterLayout.cshtml"));
        Assert.AreEqual(1, Regex.Matches(layout, "scripts/approval-badges\\.js").Count);
        var moneyIndex = layout.IndexOf("scripts/money-input.js", StringComparison.Ordinal);
        var badgeIndex = layout.IndexOf("scripts/approval-badges.js", StringComparison.Ordinal);
        var sectionIndex = layout.IndexOf("RenderSectionAsync(\"scripts\")", StringComparison.Ordinal);
        Assert.IsTrue(moneyIndex >= 0 && moneyIndex < badgeIndex);
        Assert.IsTrue(badgeIndex < sectionIndex);
        Assert.IsTrue(File.Exists(Path.Combine(AppRoot, "wwwroot", "scripts", "approval-badges.js")));
        Assert.AreEqual(1, Regex.Matches(layout, "_ApprovalBadgeMessages").Count);
        Assert.IsTrue(File.Exists(Path.Combine(AppRoot, "Views", "Shared", "_ApprovalBadgeMessages.cshtml")));
    }

    [TestMethod]
    public void ScriptTargetsInboxByPathAndUsesSafeAccessibleText()
    {
        var script = File.ReadAllText(Path.Combine(AppRoot, "wwwroot", "scripts", "approval-badges.js"));
        StringAssert.Contains(script, "a.sidebar-link[href]");
        StringAssert.Contains(script, "\"/api/approval-counts\"");
        StringAssert.Contains(script, "isBillingInboxHref");
        StringAssert.Contains(script, "credentials: \"same-origin\"");
        StringAssert.Contains(script, "cache: \"no-store\"");
        StringAssert.Contains(script, "badge.textContent = displayCount(count)");
        StringAssert.Contains(script, "badge.setAttribute(\"aria-label\", label)");
        StringAssert.Contains(script, "findProjectBillingGroupLink");
        StringAssert.Contains(script, "renderAll");
        StringAssert.Contains(script, "purchaseOrders");
        StringAssert.Contains(script, "legacyReimbursements");
        StringAssert.Contains(script, "badge.dataset.approvalBadge = kind");
        StringAssert.Contains(script, "billing");
        StringAssert.Contains(script, "approvalLabel");
        StringAssert.Contains(script, "readMessages");
        StringAssert.Contains(script, "window[stateKey]");
        StringAssert.Contains(script, "visibilitychange");
        StringAssert.Contains(script, "window.addEventListener(\"focus\"");
        StringAssert.Contains(script, "document.addEventListener(\"DOMContentLoaded\", () => api.init()");
        Assert.IsFalse(script.Contains("DOMContentLoaded\", api.init", StringComparison.Ordinal));
        Assert.IsFalse(script.Contains("innerHTML", StringComparison.Ordinal));
        Assert.IsFalse(script.Contains("console.", StringComparison.Ordinal));
        Assert.IsFalse(script.Contains("pending billing approval\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public void BadgeAccessibilityMessagesUseParityCheckedSharedResources()
    {
        var partial = File.ReadAllText(Path.Combine(AppRoot, "Views", "Shared", "_ApprovalBadgeMessages.cshtml"));
        StringAssert.Contains(partial, "IStringLocalizer<FinanceUiResource>");
        StringAssert.Contains(partial, "approval-badge-messages");
        StringAssert.Contains(partial, "{0} pending {1} approval");
        StringAssert.Contains(partial, "{0} pending approvals in {1}");

        var testScript = File.ReadAllText(Path.Combine(AppRoot, "wwwroot", "scripts", "approval-badges.test.js"));
        StringAssert.Contains(testScript, "singular: \"{0} pending {1} approval\"");
        StringAssert.Contains(testScript, "groupPlural: \"{0} pending approvals in {1}\"");
        StringAssert.Contains(testScript, "singular: \"{0} 项待审批{1}\"");
        StringAssert.Contains(testScript, "groupPlural: \"{1}中有 {0} 项待审批\"");
        StringAssert.Contains(testScript, "expense: \"费用报销\"");

        var resourceDirectory = Path.Combine(AppRoot, "Resources", "Localization");
        var cultures = Directory.GetFiles(resourceDirectory, "FinanceUiResource.*.resx")
            .Select(path => Path.GetFileNameWithoutExtension(path).Split('.').Last())
            .ToArray();
        Assert.HasCount(27, cultures);
        foreach (var culture in cultures)
        {
            var resource = File.ReadAllText(Path.Combine(resourceDirectory, $"FinanceUiResource.{culture}.resx"));
            StringAssert.Contains(resource, "name=\"{0} pending {1} approval\"");
            StringAssert.Contains(resource, "name=\"{0} pending approvals in {1}\"");
            StringAssert.Contains(resource, "name=\"legacy reimbursement\"");
            StringAssert.Contains(resource, "name=\"Leave Management\"");
        }
    }
}
