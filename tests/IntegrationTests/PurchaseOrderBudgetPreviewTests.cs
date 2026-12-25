using System.Globalization;
using AngleSharp.Html.Parser;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PurchaseOrderBudgetPreviewTests : TestBase
{
    [DataRow(99, PurchaseOrderBusinessStatus.Draft, true, 99, 101)]
    [DataRow(40, PurchaseOrderBusinessStatus.Draft, true, 40, 101)]
    [DataRow(99, PurchaseOrderBusinessStatus.Draft, false, 0, 2)]
    [DataRow(99, PurchaseOrderBusinessStatus.Approved, true, 0, 101)]
    [TestMethod]
    public async Task DetailsOnlyDeductsTheUnreservedPortion(int amount, PurchaseOrderBusinessStatus status,
        bool linked, int covered, int availableAfter)
    {
        await LoginAsAdmin();
        var tag = Guid.NewGuid().ToString("N")[..12];
        var orderId = Guid.NewGuid();
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var user = await db.Users.SingleAsync(u => u.Email == "admin@default.com");
            var company = new CompanyEntity { CompanyName = "Budget preview buyer", EntityCode = tag, CanOwnProjects = true };
            var supplier = new Supplier { Code = tag, LegalName = "Budget preview supplier" };
            var project = new Project { Code = tag, Name = "Budget preview project", Status = ProjectStatus.Active,
                Type = ProjectType.Internal, ManagerId = user.Id, OwningCompanyEntity = company, Currency = "CNY" };
            var costObject = new CostObject { Code = tag, Name = "Budget preview cost object", Kind = CostObjectKind.Project,
                Project = project, CompanyEntity = company, Currency = "CNY" };
            var contract = new PurchaseContract { ContractNo = tag, Name = "Budget preview arrangement", Project = project,
                BuyerCompanyEntity = company, Supplier = supplier, Currency = "CNY", ContractAmount = 99, Status = PurchaseContractStatus.Active };
            var budget = new ProjectBudget { Project = project, Currency = "CNY", Amount = 800, Status = ProjectBudgetStatus.Active };
            var order = new PurchaseOrder { Id = orderId, OrderNo = tag, PurchaseContract = linked ? contract : null,
                BuyerCompanyEntity = company, Supplier = supplier, Currency = "CNY", TotalAmount = amount,
                RequestedById = user.Id, RequestedByDisplayName = user.DisplayName, BusinessStatus = status };
            var line = new PurchaseOrderLine { Sequence = 1, Description = "Server", Quantity = 1, UnitPrice = amount, GrossAmount = amount };
            line.Allocations.Add(new PurchaseOrderAllocation { CostObject = costObject, Amount = amount });
            order.Lines.Add(line);
            db.AddRange(contract, budget, order,
                new ProjectCost { Project = project, CostObject = costObject, SourceType = ProjectCostSourceType.DeliveryAcceptance,
                    SourceId = tag, SourceLineId = "1", Amount = 500, Currency = "CNY", BaseAmount = 500, BaseCurrency = "CNY", Status = ProjectCostStatus.Actual },
                new ProjectBudgetCommitment { ProjectBudget = budget, SourceType = "PurchaseContract", SourceId = Guid.NewGuid().ToString(), SourceLineId = "remaining", Amount = 100 },
                new ProjectBudgetCommitment { ProjectBudget = budget,
                    SourceType = status == PurchaseOrderBusinessStatus.Approved ? "PurchaseOrder" : "PurchaseContract",
                    SourceId = (status == PurchaseOrderBusinessStatus.Approved ? orderId : contract.Id).ToString(),
                    SourceLineId = status == PurchaseOrderBusinessStatus.Approved ? "1" : "remaining", Amount = 99 });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        var html = await Http.GetStringAsync($"/PurchaseOrders/Details/{orderId}");
        var page = new HtmlParser().ParseDocument(html);
        var budgetRow = page.QuerySelector($"[data-budget-project-id='{projectId}']");
        Assert.IsNotNull(budgetRow);
        Assert.AreEqual($"CNY {covered.ToString("N2", CultureInfo.InvariantCulture)}", budgetRow.Children[4].TextContent.Trim());
        Assert.AreEqual($"CNY {availableAfter.ToString("N2", CultureInfo.InvariantCulture)}", budgetRow.Children[5].TextContent.Trim());
        if (status == PurchaseOrderBusinessStatus.Draft)
        {
            var option = page.QuerySelector($"#purchase-order-cost-object option[data-project-id='{projectId}']");
            Assert.IsNotNull(option);
            Assert.AreEqual(101m + (linked ? 99 : 0) - amount,
                decimal.Parse(option.GetAttribute("data-remaining-line-budget")!, CultureInfo.InvariantCulture));
        }
        using var verify = Server!.Services.CreateScope();
        var dbAfter = verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(status, (await dbAfter.PurchaseOrders.SingleAsync(o => o.Id == orderId)).BusinessStatus);
        Assert.AreEqual(199m, await dbAfter.ProjectBudgetCommitments.Where(c => c.ProjectBudget!.ProjectId == projectId).SumAsync(c => c.Amount));
    }
}
