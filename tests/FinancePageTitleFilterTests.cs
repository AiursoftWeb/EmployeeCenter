using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Models.BillingViewModels;
using Aiursoft.EmployeeCenter.Models.ExpenseClaimViewModels;
using Aiursoft.EmployeeCenter.Models.PaymentViewModels;
using Aiursoft.EmployeeCenter.Models.ProjectManagementViewModels;
using Aiursoft.UiStack.Layout;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class FinancePageTitleFilterTests
{
    [TestMethod]
    public void ArbitraryBusinessTitleIsNeverTranslatedWithoutExplicitMarker()
    {
        var model = new PaymentIndexViewModel { PageTitle = "Draft" };
        var context = Context(model, new ControllerStub());

        new FinancePageTitleFilter(new StubLocalizer()).OnResultExecuting(context);

        Assert.AreEqual("Draft", model.PageTitle);
    }

    [TestMethod]
    [DataRow("project")]
    [DataRow("claim")]
    [DataRow("contract")]
    [DataRow("payment")]
    public void BusinessDerivedTitlesNamedDraftRemainUnchanged(string modelKind)
    {
        UiStackLayoutViewModel model = modelKind switch
        {
            "project" => new ProjectDetailsViewModel { Project = new Aiursoft.EmployeeCenter.Entities.Project { Code = "P", Name = "Draft" }, PageTitle = "Draft" },
            "claim" => new ExpenseClaimDetailsViewModel { Claim = new Aiursoft.EmployeeCenter.Entities.ExpenseClaim { ClaimNo = "Draft", SubmitterId = "u", SubmitterDisplayName = "User", Title = "Claim" }, PageTitle = "Draft" },
            "contract" => new SalesContractDetailsViewModel { Contract = new Aiursoft.EmployeeCenter.Entities.SalesContract { ContractNo = "Draft", Name = "Contract" }, PageTitle = "Draft" },
            _ => new PaymentDetailsViewModel { Payment = new Aiursoft.EmployeeCenter.Entities.Payment { PaymentNo = "Draft", Currency = "CNY" }, PageTitle = "Draft" }
        };
        var context = Context(model, new ControllerStub());

        new FinancePageTitleFilter(new StubLocalizer()).OnResultExecuting(context);

        Assert.AreEqual("Draft", model.PageTitle);
    }

    [TestMethod]
    public void ExplicitStaticTitleKeyIsTranslatedIndependentlyOfModelValue()
    {
        var controller = new ControllerStub();
        controller.LocalizeFinancePageTitle(new PaymentIndexViewModel(), "Create Payment");
        var model = new PaymentIndexViewModel { PageTitle = "Draft" };
        var context = Context(model, controller);

        new FinancePageTitleFilter(new StubLocalizer()).OnResultExecuting(context);

        Assert.AreEqual("创建付款", model.PageTitle);
    }

    [TestMethod]
    public void StaticControllerActionsUseExplicitTitleMarkersWhileBusinessDetailsDoNot()
    {
        var appRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../..", "src", "Aiursoft.EmployeeCenter", "Controllers"));
        var payments = File.ReadAllText(Path.Combine(appRoot, "PaymentsController.cs"));
        var projects = File.ReadAllText(Path.Combine(appRoot, "ProjectManagementController.cs"));
        var claims = File.ReadAllText(Path.Combine(appRoot, "ExpenseClaimsController.cs"));
        var contracts = File.ReadAllText(Path.Combine(appRoot, "SalesContractsController.cs"));

        StringAssert.Contains(payments, "[FinancePageTitle(\"Direct payment (not supplier payable)\")]");
        StringAssert.Contains(payments, "[FinancePageTitle(\"Supplier payable payment\")]");
        StringAssert.Contains(payments, "PageTitle = payment.PaymentNo");
        StringAssert.Contains(projects, "PageTitle = project.Name");
        StringAssert.Contains(claims, "PageTitle = claim.ClaimNo");
        StringAssert.Contains(contracts, "PageTitle = contract.ContractNo");
    }

    private static ResultExecutingContext Context(object model, Controller controller)
    {
        var http = new DefaultHttpContext();
        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var result = new ViewResult { ViewData = controller.ViewData, ViewName = "Index" };
        result.ViewData.Model = model;
        return new ResultExecutingContext(actionContext, [], result, controller);
    }

    private sealed class ControllerStub : Controller;

    private sealed class StubLocalizer : IStringLocalizer<FinanceUiResource>
    {
        public LocalizedString this[string name] => new(name, name == "Create Payment" ? "创建付款" : $"translated:{name}");
        public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(this[name].Value, arguments));
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }
}
