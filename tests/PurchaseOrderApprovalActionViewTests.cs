namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class PurchaseOrderApprovalActionViewTests
{
    private static readonly string RepositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    private static readonly string AppRoot = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter");

    [TestMethod]
    public void PurchaseOrderRejectionRequiresBrowserAndServerConfirmation()
    {
        var view = File.ReadAllText(Path.Combine(AppRoot, "Views", "PurchaseOrders", "Details.cshtml"));
        var script = File.ReadAllText(Path.Combine(AppRoot, "wwwroot", "scripts", "purchase-order-approval-actions.js"));
        var model = File.ReadAllText(Path.Combine(AppRoot, "Models", "ProcurementViewModels", "ProcurementViewModels.cs"));

        StringAssert.Contains(view, "name=\"PermanentRejectConfirmed\"");
        StringAssert.Contains(view, "data-reject-confirmation-message");
        StringAssert.Contains(view, "purchase-order-approval-actions.js");
        StringAssert.Contains(script, "window.confirm");
        StringAssert.Contains(script, "confirmation.value = \"true\"");
        StringAssert.Contains(model, "Permanent rejection must be explicitly confirmed.");
    }
}
