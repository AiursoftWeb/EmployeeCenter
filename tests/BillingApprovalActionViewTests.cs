namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class BillingApprovalActionViewTests
{
    private static readonly string RepositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    private static readonly string AppRoot = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter");

    [TestMethod]
    public void ApplicationDetailsUsesSeparatedConfirmationOnlyActions()
    {
        var view = File.ReadAllText(Path.Combine(AppRoot, "Views", "Billing", "ApplicationDetails.cshtml"));
        var approvalBlock = Regex.Match(view, "@if \\(Model\\.CurrentTask != null\\).*?@if \\(Model\\.CanIssue", RegexOptions.Singleline).Value;
        Assert.IsFalse(string.IsNullOrEmpty(approvalBlock));
        StringAssert.Contains(approvalBlock, "data-billing-approval-section");
        StringAssert.Contains(approvalBlock, "data-billing-danger-zone");
        StringAssert.Contains(approvalBlock, "Danger Zone");
        StringAssert.Contains(approvalBlock, "data-billing-action=\"Approved\"");
        StringAssert.Contains(approvalBlock, "data-billing-action=\"Returned\"");
        StringAssert.Contains(approvalBlock, "data-billing-action=\"Rejected\"");
        Assert.HasCount(3, Regex.Matches(approvalBlock, "data-billing-action=\"").Cast<Match>().ToArray());
        Assert.HasCount(3, Regex.Matches(approvalBlock, "<button type=\"button\" class=\"btn btn-(success|warning|danger)\" data-billing-action=").Cast<Match>().ToArray());
        Assert.HasCount(1, Regex.Matches(approvalBlock, "type=\"submit\"").Cast<Match>().ToArray());
        StringAssert.Contains(approvalBlock, "data-billing-confirm disabled");
        StringAssert.Contains(approvalBlock, "I understand this permanently rejects the invoice application.");
    }

    [TestMethod]
    public void DialogContainsTrustedSummaryAndPageLoadsReusableScriptOnce()
    {
        var view = File.ReadAllText(Path.Combine(AppRoot, "Views", "Billing", "ApplicationDetails.cshtml"));
        foreach (var field in new[] { "application-number", "applicant-name", "contract-number", "requested-amount", "approval-step" })
            StringAssert.Contains(view, $"data-billing-summary=\"{field}\"");
        foreach (var attribute in new[] { "data-application-number", "data-applicant-name", "data-contract-number", "data-requested-amount", "data-currency", "data-approval-step" })
            StringAssert.Contains(view, attribute);
        StringAssert.Contains(view, "data-billing-approval-dialog");
        StringAssert.Contains(view, "name=\"PermanentRejectConfirmed\" value=\"false\" data-billing-permanent-input");
        StringAssert.Contains(view, "data-billing-reject-checkbox");
        Assert.AreEqual(1, Regex.Matches(view, "name=\"PermanentRejectConfirmed\"").Count);
        Assert.AreEqual(1, Regex.Matches(view, "scripts/billing-approval-actions\\.js").Count);
        Assert.IsTrue(File.Exists(Path.Combine(AppRoot, "wwwroot", "scripts", "billing-approval-actions.js")));
    }

    [TestMethod]
    public void ApprovalScriptDoesNotRenderUntrustedHtml()
    {
        var script = File.ReadAllText(Path.Combine(AppRoot, "wwwroot", "scripts", "billing-approval-actions.js"));
        StringAssert.Contains(script, "textContent");
        StringAssert.Contains(script, "event.submitter !== confirmButton");
        StringAssert.Contains(script, "Processing...");
        StringAssert.Contains(script, "event.key === \"Enter\"");
        Assert.IsFalse(script.Contains("addEventListener(\"DOMContentLoaded\", api.init", StringComparison.Ordinal));
        StringAssert.Contains(script, "addEventListener(\"DOMContentLoaded\", () => api.init()");
        StringAssert.Contains(script, "scope?.querySelectorAll ? scope : document");
        Assert.IsFalse(script.Contains("innerHTML", StringComparison.Ordinal));
    }
}
