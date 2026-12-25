using Aiursoft.EmployeeCenter.Services.Approvals;
using AngleSharp.Html.Parser;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ReturnedPurchaseOrderInboxTests : TestBase
{
    [TestMethod]
    public async Task ReturnedOrderShowsCurrentReasonAndDetailsActionOnlyInRequestersTodos()
    {
        var (requesterEmail, requesterPassword) = await RegisterAndLoginAsync();
        var (reviewerEmail, reviewerPassword) = await RegisterAndLoginAsync();
        const string currentReason = "Please revise the delivery schedule.";
        const string priorReason = "Earlier attempt needs a quote.";
        Guid orderId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var requester = await db.Users.SingleAsync(user => user.Email == requesterEmail);
            var reviewer = await db.Users.SingleAsync(user => user.Email == reviewerEmail);
            var order = new PurchaseOrder
            {
                OrderNo = "PO-RETURNED-INBOX", Currency = "CNY", TotalAmount = 100m,
                BusinessStatus = PurchaseOrderBusinessStatus.Returned, ApprovalStatus = PurchaseOrderApprovalStatus.Returned,
                BuyerCompanyEntity = new CompanyEntity { EntityCode = "RETURN-INBOX", CompanyName = "Inbox buyer" },
                Supplier = new Supplier { Code = "RETURN-INBOX", LegalName = "Inbox supplier" },
                RequestedById = requester.Id, RequestedByDisplayName = requester.DisplayName
            };
            order.ApprovalTasks.Add(new PurchaseOrderApprovalTask
            {
                Attempt = 1, Sequence = 1, StepType = PurchaseOrderApprovalStepType.ProjectManager,
                Status = PurchaseOrderApprovalTaskStatus.Returned, AssigneeUserId = reviewer.Id, Comment = priorReason
            });
            order.ApprovalTasks.Add(new PurchaseOrderApprovalTask
            {
                Attempt = 2, Sequence = 1, StepType = PurchaseOrderApprovalStepType.ProjectManager,
                Status = PurchaseOrderApprovalTaskStatus.Returned, AssigneeUserId = reviewer.Id, Comment = currentReason
            });
            db.PurchaseOrders.Add(order);
            await db.SaveChangesAsync();
            orderId = order.Id;
        }

        var parser = new HtmlParser();
        var todoSelector = $"#purchase-orders-actionable.show.active tr[data-order-id='{orderId}']";
        await LoginAsAsync(requesterEmail, requesterPassword);
        var requesterPage = parser.ParseDocument(await Http.GetStringAsync("/PurchaseOrders/Index?culture=en-US&ui-culture=en-US"));
        var row = requesterPage.QuerySelector(todoSelector);
        Assert.IsNotNull(row);
        Assert.HasCount(1, requesterPage.QuerySelectorAll(todoSelector));
        Assert.AreEqual("Returned for revision", row.QuerySelector(".badge")?.TextContent.Trim());
        Assert.Contains(currentReason, row.TextContent);
        Assert.DoesNotContain(priorReason, row.TextContent);
        Assert.AreEqual("Inbox supplier", row.Children[2].TextContent.Trim());
        Assert.AreEqual("Edit", row.QuerySelector($"a[href='/PurchaseOrders/Details/{orderId}']")?.TextContent.Trim());
        var requesterCounts = await Http.GetFromJsonAsync<ApprovalCountSnapshot>("/api/approval-counts");
        Assert.AreEqual(1, requesterCounts!.PurchaseOrderReturns);

        await LoginAsAsync(reviewerEmail, reviewerPassword);
        var reviewerPage = parser.ParseDocument(await Http.GetStringAsync("/PurchaseOrders/Index"));
        Assert.IsNull(reviewerPage.QuerySelector(todoSelector));
        Assert.DoesNotContain(currentReason, reviewerPage.QuerySelector("#purchase-orders-actionable")!.TextContent);
        Assert.Contains(currentReason, reviewerPage.QuerySelector("#purchase-orders-history")!.TextContent);
        var reviewerCounts = await Http.GetFromJsonAsync<ApprovalCountSnapshot>("/api/approval-counts");
        Assert.AreEqual(0, reviewerCounts!.PurchaseOrderReturns);
    }
}
