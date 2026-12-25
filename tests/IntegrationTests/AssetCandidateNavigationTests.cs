using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class AssetCandidateNavigationTests : TestBase
{
    [TestMethod]
    public async Task ConfirmedCandidateRegistersOneCnyAsset()
    {
        await LoginAsAdmin();
        var candidate = new AssetCandidate
        {
            DeliveryAcceptanceId = Guid.NewGuid(), AcceptanceNo = "DA-ASSET-TEST",
            PurchaseOrderId = Guid.NewGuid(), PurchaseOrderNo = "PO-ASSET-TEST",
            PurchaseOrderLineId = 2, Description = "Monitor", BuyerCompanyName = "Buyer",
            SupplierName = "Supplier", Currency = "CNY", AcceptedAmount = 233m,
            AcceptedAt = DateTime.UtcNow.Date, Status = AssetCandidateStatus.ConfirmedForRegistration
        };
        int modelId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var category = new AssetCategory { Name = "Test category", Code = "TEST" };
            var model = new AssetModel { ModelName = "Test model", Brand = "Test", Category = category };
            db.AssetModels.Add(model);
            db.AssetCandidates.Add(candidate);
            await db.SaveChangesAsync();
            modelId = model.Id;
        }

        var form = await Http.GetAsync($"/Assets/Create?assetCandidateId={candidate.Id}");
        form.EnsureSuccessStatusCode();
        var html = await form.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "PO-ASSET-TEST");
        StringAssert.Contains(html, "name=\"PurchasePrice\" value=\"233\"");
        StringAssert.Contains(html, "name=\"AssetCandidateId\"");
        StringAssert.Contains(html, "Awaiting supplier invoice");
        StringAssert.Contains(html, "Supplier");
        Assert.DoesNotContain("name=\"VendorId\"", html);
        Assert.DoesNotContain("name=\"InvoiceFileUrl\"", html);
        Assert.DoesNotContain("name=\"IsReimbursed\"", html);
        var response = await PostForm("/Assets/Create", new Dictionary<string, string>
        {
            ["AssetCandidateId"] = candidate.Id.ToString(), ["AssetTag"] = "IGNORED-CLIENT-VALUE",
            ["ModelId"] = modelId.ToString(), ["Status"] = "Idle",
            ["PurchasePrice"] = "233", ["PurchaseDate"] = candidate.AcceptedAt.ToString("yyyy-MM-dd")
        }, tokenUrl: "/Assets/Create?assetCandidateId=" + candidate.Id);
        AssertRedirect(response, "/Assets");

        using var scope2 = Server!.Services.CreateScope();
        var verificationDb = scope2.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var asset = await verificationDb.Assets.SingleAsync();
        Assert.StartsWith("ASM-", asset.AssetTag);
        Assert.AreNotEqual("IGNORED-CLIENT-VALUE", asset.AssetTag);
        Assert.AreEqual("CNY", asset.Currency);
        Assert.AreEqual(candidate.Id, asset.AssetCandidateId);
        Assert.AreEqual(233m, asset.PurchasePrice);
        var editPage = await Http.GetAsync($"/Assets/Edit/{asset.Id}");
        editPage.EnsureSuccessStatusCode();
        var editHtml = await editPage.Content.ReadAsStringAsync();
        StringAssert.Contains(editHtml, "Awaiting supplier invoice");
        Assert.DoesNotContain("name=\"InvoiceFileUrl\"", editHtml);
        Assert.DoesNotContain("name=\"IsReimbursed\"", editHtml);
        var details = await Http.GetAsync($"/Assets/Details/{asset.Id}");
        details.EnsureSuccessStatusCode();
        StringAssert.Contains(await details.Content.ReadAsStringAsync(), "Awaiting supplier invoice");
        var tamperedEdit = await PostForm("/Assets/Edit", new Dictionary<string, string>
        {
            ["Id"] = asset.Id.ToString(), ["AssetTag"] = asset.AssetTag,
            ["ModelId"] = modelId.ToString(), ["Status"] = "Idle", ["PurchasePrice"] = "233",
            ["PurchaseDate"] = candidate.AcceptedAt.ToString("yyyy-MM-dd"), ["IsReimbursed"] = "true"
        }, tokenUrl: $"/Assets/Edit/{asset.Id}");
        Assert.AreEqual(HttpStatusCode.OK, tamperedEdit.StatusCode);
        verificationDb.ChangeTracker.Clear();
        Assert.IsFalse((await verificationDb.Assets.SingleAsync(item => item.Id == asset.Id)).IsReimbursed);
        AssertRedirect(await Http.GetAsync($"/Assets/Create?assetCandidateId={candidate.Id}"), "/Assets/Candidates");
        var duplicate = await PostForm("/Assets/Create", new Dictionary<string, string>
        {
            ["AssetCandidateId"] = candidate.Id.ToString(), ["AssetTag"] = "ASSET-DUPLICATE-TEST",
            ["ModelId"] = modelId.ToString(), ["Status"] = "Idle",
            ["PurchasePrice"] = "233", ["PurchaseDate"] = candidate.AcceptedAt.ToString("yyyy-MM-dd")
        }, tokenUrl: "/Assets");
        Assert.AreEqual(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.AreEqual(1, await verificationDb.Assets.CountAsync(item => item.AssetCandidateId == candidate.Id));
    }

    [TestMethod]
    public async Task ResolutionReturnsToCandidatesAndGetDoesNotResolveAnything()
    {
        await LoginAsAdmin();
        var candidate = new AssetCandidate
        {
            DeliveryAcceptanceId = Guid.NewGuid(),
            AcceptanceNo = "DA-NAVIGATION-TEST",
            PurchaseOrderId = Guid.NewGuid(),
            PurchaseOrderNo = "PO-NAVIGATION-TEST",
            PurchaseOrderLineId = 1,
            Description = "Test asset",
            BuyerCompanyName = "Buyer",
            SupplierName = "Supplier",
            Currency = "CNY"
        };
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.AssetCandidates.Add(candidate);
            await db.SaveChangesAsync();
        }

        var candidates = await Http.GetAsync("/Assets/Candidates");
        candidates.EnsureSuccessStatusCode();
        AssertRedirect(await Http.GetAsync("/Assets/ResolveCandidate"), "/Assets/Candidates");

        var token = await GetAntiCsrfToken("/Assets/Candidates");
        var response = await PostForm("/Assets/ResolveCandidate", new Dictionary<string, string>
        {
            ["Id"] = candidate.Id.ToString(),
            ["Reason"] = "Verified against delivery evidence",
            ["Resolution"] = "ConfirmedForRegistration"
        }, tokenUrl: "/Assets/Candidates");
        AssertRedirect(response, "/Assets/Candidates");
        using var verificationScope = Server!.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(AssetCandidateStatus.ConfirmedForRegistration,
            (await verificationDb.AssetCandidates.SingleAsync(item => item.Id == candidate.Id)).Status);

        var staleResponse = await PostForm("/Assets/ResolveCandidate", new Dictionary<string, string>
        {
            ["Id"] = Guid.NewGuid().ToString(),
            ["Reason"] = "Stale candidate",
            ["Resolution"] = "NotAnAsset",
            ["__RequestVerificationToken"] = token
        }, tokenUrl: "/Assets/Candidates");
        AssertRedirect(staleResponse, "/Assets/Candidates");
    }
}
