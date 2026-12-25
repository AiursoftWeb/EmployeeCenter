using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PurchaseContractDraftDeletionTests : TestBase
{
    [TestMethod]
    public async Task CancelBudgetLinkedArrangementReleasesWithoutDeletingEvidence()
    {
        await LoginAsAdmin();
        var (id, _, _) = await SeedAsync();
        long version;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.PurchaseContracts.Include(item => item.Project).SingleAsync(item => item.Id == id);
            var budget = new ProjectBudget { ProjectId = contract.ProjectId, Currency = "CNY", Amount = 100m, Status = ProjectBudgetStatus.Active };
            db.Add(budget); await db.SaveChangesAsync();
            var finance = scope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Services.ProjectFinance.ProjectFinanceService>();
            await finance.ReserveContractAsync(contract);
            contract.ConfirmationAssigneeId = "pending-reviewer";
            await db.SaveChangesAsync(); version = contract.Version;
        }
        await LoginAsAdmin();
        var form = new Dictionary<string, string> { ["version"] = version.ToString(), ["reason"] = "No longer required" };
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm($"/PurchaseContracts/Cancel/{id}", form, $"/PurchaseContracts/Details/{id}", false)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Redirect, (await PostForm($"/PurchaseContracts/Cancel/{id}", form, $"/PurchaseContracts/Details/{id}")).StatusCode);
        using var verify = Server.Services.CreateScope();
        var context = verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(PurchaseContractStatus.Cancelled, (await context.PurchaseContracts.SingleAsync(item => item.Id == id)).Status);
        Assert.AreEqual(BudgetCommitmentStatus.Released, (await context.ProjectBudgetCommitments.SingleAsync(item => item.SourceId == id.ToString())).Status);
        Assert.AreEqual(1, await context.AttachmentLinks.CountAsync(item => item.OwnerId == id.ToString()));
    }

    private string _actorEmail = "admin@default.com";

    private async Task<(Guid id, long version, string number)> SeedAsync(bool permission = true,
        PurchaseContractStatus status = PurchaseContractStatus.Draft, string? reference = null)
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var admin = await db.Users.SingleAsync(user => user.Email == _actorEmail);
        if (permission)
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = admin.Id,
                ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
        var company = new CompanyEntity { CompanyName = "Deletion company", EntityCode = $"DEL-{Guid.NewGuid():N}", CanOwnProjects = true };
        var contract = new PurchaseContract
        {
            ContractNo = $"HTTP-DELETE-{Guid.NewGuid():N}", Name = "Draft deletion HTTP test",
            Currency = "CNY", ContractAmount = 100m, SignedAt = DateTime.UtcNow.Date,
            Status = status, CreatedById = admin.Id, BuyerCompanyEntity = company,
            Project = new Project
            {
                Code = $"DEL-{Guid.NewGuid():N}"[..20], Name = "Deletion project", Currency = "CNY",
                Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, ManagerId = admin.Id,
                OwningCompanyEntity = company,
                Customer = new Customer { Code = $"DEL-{Guid.NewGuid():N}", LegalName = "Test customer",
                    CompanyEntity = new CompanyEntity { CompanyName = "Test customer", EntityCode = $"DEL-{Guid.NewGuid():N}", CanBeCustomer = true } }
            },
            Supplier = new Supplier { Code = $"DEL-{Guid.NewGuid():N}", LegalName = "Test supplier", IsActive = true }
        };
        db.PurchaseContracts.Add(contract);
        db.AttachmentLinks.Add(new AttachmentLink
        {
            OwnerType = AttachmentOwnerType.PurchaseContract, OwnerId = contract.Id.ToString(), Category = AttachmentCategory.Contract,
            Attachment = new Attachment { StoragePath = $"business-attachments/{admin.Id}/retained.pdf", OriginalFileName = "retained.pdf",
                Size = 10, Sha256 = new string('a', 64), StorageArea = AttachmentStorageArea.Vault, UploadedById = admin.Id }
        });
        if (reference != null)
        {
            var order = new PurchaseOrder { OrderNo = $"DEL-{Guid.NewGuid():N}"[..30], Currency = "CNY", BuyerCompanyEntity = company,
                Supplier = contract.Supplier, RequestedById = admin.Id, RequestedByDisplayName = admin.DisplayName };
            db.PurchaseOrders.Add(order);
            if (reference == "order") order.PurchaseContract = contract;
            else db.PurchaseContractPaymentMilestones.Add(new PurchaseContractPaymentMilestone
                { PurchaseContract = contract, PurchaseOrder = order, Trigger = "Referenced", Amount = 1m });
        }
        await db.SaveChangesAsync();
        return (contract.Id, contract.Version, contract.ContractNo);
    }

    private Task<HttpResponseMessage> DeleteAsync(Guid id, long version, string reason, bool token = true) =>
        PostForm($"/PurchaseContracts/DeleteDraft/{id}", new Dictionary<string, string>
        { ["version"] = version.ToString(), ["reason"] = reason }, $"/PurchaseContracts/Details/{id}", token);

    [TestMethod]
    public async Task ContractDraftDeletionHttpRetainsDetailsAuditAndHidesList()
    {
        await LoginAsAdmin();
        var (id, version, number) = await SeedAsync();
        var details = await Http.GetStringAsync($"/PurchaseContracts/Details/{id}");
        Assert.DoesNotContain("DeleteDraft", details);
        Assert.DoesNotContain("删除采购预付安排草稿", WebUtility.HtmlDecode(details));
        var beforeDeletion = WebUtility.HtmlDecode(await Http.GetStringAsync("/PurchaseContracts"));
        Assert.Contains($"/PurchaseContracts/DeleteDraft/{id}", beforeDeletion);
        Assert.DoesNotContain("<details>", beforeDeletion);
        Assert.DoesNotContain("<summary", beforeDeletion);
        Assert.AreEqual(1, Regex.Matches(beforeDeletion, "id=\"delete-contract-draft-modal\"").Count);
        Assert.Contains("删除采购预付安排草稿", beforeDeletion);
        Assert.Contains("data-bs-toggle=\"modal\" data-bs-target=\"#delete-contract-draft-modal\"", beforeDeletion);
        Assert.Contains("name=\"reason\" maxlength=\"1000\" required", beforeDeletion);
        Assert.Contains($"data-contract-version=\"{version}\"", beforeDeletion);
        Assert.Contains($"data-contract-id=\"{id}\"", beforeDeletion);
        Assert.Contains($"data-contract-number=\"{number}\"", beforeDeletion);
        Assert.Contains("data-contract-name=\"Draft deletion HTTP test\"", beforeDeletion);
        Assert.Contains("purchase-contract-draft-deletion.js", beforeDeletion);
        Assert.Contains("data-bs-dismiss=\"modal\">取消", beforeDeletion);
        Assert.Contains("for=\"delete-contract-draft-reason\"", beforeDeletion);
        Assert.Contains("method=\"post\"", beforeDeletion);
        Assert.Contains("name=\"__RequestVerificationToken\"", beforeDeletion);
        Assert.Contains("合同数据、附件及审计记录均保留", beforeDeletion);
        var response = await DeleteAsync(id, version, "Duplicate draft");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var index = await Http.GetStringAsync(response.Headers.Location!);
        Assert.DoesNotContain(number, index);
        Assert.Contains("审计记录已保留", WebUtility.HtmlDecode(index));
        details = await Http.GetStringAsync($"/PurchaseContracts/Details/{id}");
        Assert.Contains(number, details);
        Assert.Contains("retained.pdf", details);
        Assert.DoesNotContain("/PurchaseContracts/DeleteDraft/", details);
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(PurchaseContractStatus.Cancelled, (await db.PurchaseContracts.SingleAsync(item => item.Id == id)).Status);
        Assert.IsTrue(await db.AttachmentLinks.AnyAsync(item => item.OwnerId == id.ToString() && item.RemovedAt == null));
        Assert.IsTrue(await db.AuditEntries.AnyAsync(item => item.TargetId == id.ToString() && item.Action == "DraftDeleted"));
        Assert.IsTrue(await db.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractDraftDeleted" && item.PayloadJson.Contains(id.ToString())));
    }

    [TestMethod]
    [DataRow("draft", true)]
    [DataRow("nonmanager", false)]
    [DataRow("active", false)]
    [DataRow("submitted", false)]
    [DataRow("order", false)]
    [DataRow("milestone", false)]
    public async Task ContractListOperationsOnlyExposeEligibleDraftDeletion(string scenario, bool canDelete)
    {
        if (scenario == "nonmanager")
        {
            var account = await RegisterAndLoginAsync();
            _actorEmail = account.email;
        }
        else await LoginAsAdmin();
        var (id, _, _) = await SeedAsync(permission: scenario != "nonmanager",
            status: scenario == "active" ? PurchaseContractStatus.Active : PurchaseContractStatus.Draft,
            reference: scenario is "order" or "milestone" ? scenario : null);
        if (scenario == "submitted")
        {
            using var scope = Server!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
            contract.ConfirmationAssigneeId = contract.CreatedById;
            contract.ConfirmationSubmittedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        var index = WebUtility.HtmlDecode(await Http.GetStringAsync("/PurchaseContracts"));
        var headers = Regex.Match(index, "<thead>.*?</thead>", RegexOptions.Singleline).Value;
        Assert.IsTrue(Regex.IsMatch(headers, "<th>[^<]+</th><th>操作</th></tr></thead>$"),
            "Operations must immediately follow the status column.");
        var row = Regex.Matches(index, "<tr>.*?</tr>", RegexOptions.Singleline)
            .Single(match => match.Value.Contains($"/PurchaseContracts/Details/{id}")).Value;
        Assert.AreEqual(6, Regex.Matches(row, "<td>").Count);
        Assert.AreEqual(canDelete, row.Contains($"/PurchaseContracts/DeleteDraft/{id}"));
        Assert.AreEqual(canDelete, row.Contains("data-bs-target=\"#delete-contract-draft-modal\""));
        Assert.DoesNotContain("<form", row);
        Assert.DoesNotContain("<textarea", row);
        Assert.DoesNotContain("<details", row);
        Assert.AreEqual(index.Contains("data-bs-target=\"#delete-contract-draft-modal\"") ? 1 : 0,
            Regex.Matches(index, "id=\"delete-contract-draft-modal\"").Count);
        Assert.DoesNotContain($"href=\"/PurchaseContracts/DeleteDraft/{id}\"", row);
        var details = WebUtility.HtmlDecode(await Http.GetStringAsync($"/PurchaseContracts/Details/{id}"));
        Assert.DoesNotContain("DeleteDraft", details);
        Assert.DoesNotContain("删除采购预付安排草稿", details);
    }

    [TestMethod]
    public async Task ContractDraftDeletionModalIsSharedAndEncodesContractMetadata()
    {
        await LoginAsAdmin();
        var first = await SeedAsync();
        var second = await SeedAsync();
        const string unsafeName = "<img src=x onerror=alert(1)> \" & 合同";
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            (await db.PurchaseContracts.SingleAsync(item => item.Id == first.id)).Name = unsafeName;
            await db.SaveChangesAsync();
        }
        var index = await Http.GetStringAsync("/PurchaseContracts");
        Assert.AreEqual(1, Regex.Matches(index, "id=\"delete-contract-draft-modal\"").Count);
        Assert.AreEqual(1, Regex.Matches(index, "id=\"delete-contract-draft-form\"").Count);
        Assert.Contains($"data-delete-url=\"/PurchaseContracts/DeleteDraft/{first.id}\"", index);
        Assert.Contains($"data-delete-url=\"/PurchaseContracts/DeleteDraft/{second.id}\"", index);
        Assert.DoesNotContain(unsafeName, index);
        var encodedName = Regex.Match(index, $"data-contract-id=\"{first.id}\".*?data-contract-name=\"([^\"]*)\"", RegexOptions.Singleline).Groups[1].Value;
        Assert.AreEqual(unsafeName, WebUtility.HtmlDecode(encodedName));
    }

    [TestMethod]
    public async Task ContractDraftDeletionHttpRequiresPermissionAndAntiforgery()
    {
        var account = await RegisterAndLoginAsync();
        _actorEmail = account.email;
        var (id, version, _) = await SeedAsync(false);
        Assert.DoesNotContain("DeleteDraft", await Http.GetStringAsync($"/PurchaseContracts/Details/{id}"));
        var denied = await PostForm($"/PurchaseContracts/DeleteDraft/{id}", new Dictionary<string, string>
        { ["version"] = version.ToString(), ["reason"] = "Reason" }, "/Account/Login");
        Assert.AreEqual(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Contains("/Error/Code403", denied.Headers.Location!.ToString());
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.Email == _actorEmail);
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = admin.Id,
                ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            await db.SaveChangesAsync();
        }
        await LoginAsAsync(account.email, account.password);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await DeleteAsync(id, version, "Reason", false)).StatusCode);
    }

    [TestMethod]
    [DataRow("reason")]
    [DataRow("stale")]
    [DataRow("active")]
    [DataRow("order")]
    [DataRow("milestone")]
    [DataRow("submitted")]
    public async Task ContractDraftDeletionHttpRejectsUnsafeRequestWithMessage(string scenario)
    {
        await LoginAsAdmin();
        var (id, version, _) = await SeedAsync(status: scenario == "active" ? PurchaseContractStatus.Active : PurchaseContractStatus.Draft,
            reference: scenario is "order" or "milestone" ? scenario : null);
        if (scenario == "submitted")
        {
            using var submissionScope = Server!.Services.CreateScope();
            var submissionDb = submissionScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await submissionDb.PurchaseContracts.SingleAsync(item => item.Id == id);
            contract.ConfirmationAssigneeId = contract.CreatedById;
            contract.ConfirmationSubmittedAt = DateTime.UtcNow;
            await submissionDb.SaveChangesAsync();
            version = contract.Version;
        }
        var response = await DeleteAsync(id, scenario == "stale" ? version - 1 : version, scenario == "reason" ? " " : "Reason");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var details = await Http.GetStringAsync(response.Headers.Location!);
        Assert.Contains("alert-danger", details);
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreNotEqual(PurchaseContractStatus.Cancelled, (await db.PurchaseContracts.SingleAsync(item => item.Id == id)).Status);
        Assert.IsFalse(await db.AuditEntries.AnyAsync(item => item.TargetId == id.ToString() && item.Action == "DraftDeleted"));
        Assert.IsFalse(await db.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractDraftDeleted" && item.PayloadJson.Contains(id.ToString())));
    }

    [TestMethod]
    public async Task ContractAttachmentAutoUploadHttpIsIdempotentAndDoesNotSubmit()
    {
        await LoginAsAdmin();
        var (id, _, _) = await SeedAsync();
        string actorId;
        using (var scope = Server!.Services.CreateScope())
            actorId = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().Users.SingleAsync(user => user.Email == _actorEmail)).Id;
        var path = $"business-attachments/{actorId}/auto-upload.pdf";
        await using (var stream = new MemoryStream("%PDF-1.4 test"u8.ToArray()))
            await GetService<Aiursoft.EmployeeCenter.Services.FileStorage.StorageService>().SaveFromStream(path, stream, isVault: true);
        var form = new Dictionary<string, string> { ["storagePath"] = path, ["category"] = "Contract" };
        var details = await Http.GetStringAsync($"/PurchaseContracts/Details/{id}");
        Assert.Contains("purchase-contract-attachment-upload.js", details);
        Assert.DoesNotContain("purchase-contract-upload", details);
        Assert.IsTrue(details.IndexOf("id=\"purchase-contract-attachment-category\"") < details.IndexOf("id=\"purchase-contract-attachment-file\""));
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.AreEqual(HttpStatusCode.Redirect, (await PostForm($"/PurchaseContracts/AddAttachment/{id}", form, $"/PurchaseContracts/Details/{id}")).StatusCode);
        using var verification = Server!.Services.CreateScope();
        var db = verification.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
        Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
        Assert.IsNull(contract.ConfirmationAssigneeId);
        Assert.IsNull(contract.ConfirmationSubmittedAt);
        Assert.AreEqual(1, await db.Attachments.CountAsync(item => item.StoragePath == path));
        Assert.AreEqual(1, await db.AttachmentLinks.CountAsync(item => item.OwnerId == id.ToString() && item.Attachment!.StoragePath == path));
        Assert.IsFalse(await db.PurchaseContractPaymentMilestones.AnyAsync(item => item.PurchaseContractId == id));
    }

    [TestMethod]
    [DataRow("invalidPath", "Contract")]
    [DataRow("", "Contract")]
    [DataRow("business-attachments/no-file.pdf", "999")]
    public async Task ContractAttachmentHttpRejectsInvalidPathOrCategory(string path, string category)
    {
        await LoginAsAdmin();
        var (id, _, _) = await SeedAsync();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm($"/PurchaseContracts/AddAttachment/{id}",
            new Dictionary<string, string> { ["storagePath"] = path, ["category"] = category }, $"/PurchaseContracts/Details/{id}")).StatusCode);
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("reason")]
    [DataRow("stale")]
    [DataRow("active")]
    [DataRow("order")]
    [DataRow("milestone")]
    [DataRow("confirmation")]
    [DataRow("other-contract")]
    [DataRow("token")]
    public async Task ContractAttachmentUnlinkHttpPreservesFileAndOtherLinks(string scenario)
    {
        await LoginAsAdmin();
        var (id, version, _) = await SeedAsync(status: scenario == "active" ? PurchaseContractStatus.Active : PurchaseContractStatus.Draft,
            reference: scenario is "order" or "milestone" ? scenario : null);
        long linkId;
        Guid attachmentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var link = await db.AttachmentLinks.SingleAsync(item => item.OwnerId == id.ToString());
            linkId = link.Id;
            attachmentId = link.AttachmentId;
            db.AttachmentLinks.Add(new AttachmentLink { AttachmentId = attachmentId, OwnerType = AttachmentOwnerType.Project, OwnerId = "999999", Category = AttachmentCategory.General });
            if (scenario == "confirmation")
            {
                var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
                contract.ConfirmationAssigneeId = contract.CreatedById;
                await db.SaveChangesAsync();
                version = contract.Version;
            }
            else await db.SaveChangesAsync();
        }
        var requestId = scenario == "other-contract" ? (await SeedAsync()).id : id;
        var response = await PostForm($"/PurchaseContracts/RemoveAttachment/{requestId}", new Dictionary<string, string>
            { ["linkId"] = linkId.ToString(), ["version"] = (scenario == "stale" ? version - 1 : version).ToString(),
                ["reason"] = scenario == "reason" ? " " : "Wrong original" }, $"/PurchaseContracts/Details/{requestId}", scenario != "token");
        Assert.AreEqual(scenario switch { "success" => HttpStatusCode.Redirect, "stale" => HttpStatusCode.Conflict,
            "other-contract" => HttpStatusCode.NotFound, _ => HttpStatusCode.BadRequest }, response.StatusCode);
        using var verification = Server!.Services.CreateScope();
        var verify = verification.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(scenario == "success", (await verify.AttachmentLinks.SingleAsync(item => item.Id == linkId)).RemovedAt.HasValue);
        Assert.IsNull((await verify.Attachments.SingleAsync(item => item.Id == attachmentId)).DeletedAt);
        Assert.IsTrue(await verify.AttachmentLinks.AnyAsync(item => item.AttachmentId == attachmentId && item.OwnerType == AttachmentOwnerType.Project && item.RemovedAt == null));
        Assert.AreEqual(scenario == "success", await verify.AuditEntries.AnyAsync(item => item.TargetId == id.ToString() && item.Action == "DraftAttachmentUnlinked"));
        Assert.AreEqual(scenario == "success", await verify.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractDraftAttachmentUnlinked" && item.PayloadJson.Contains(id.ToString())));
    }

    [TestMethod]
    public async Task ContractAttachmentHttpRequiresManagementPermission()
    {
        var account = await RegisterAndLoginAsync();
        _actorEmail = account.email;
        var (id, version, _) = await SeedAsync(false);
        long linkId;
        using (var scope = Server!.Services.CreateScope())
            linkId = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().AttachmentLinks.SingleAsync(item => item.OwnerId == id.ToString())).Id;
        foreach (var action in new[] { "AddAttachment", "RemoveAttachment" })
        {
            var response = await PostForm($"/PurchaseContracts/{action}/{id}", new Dictionary<string, string>
                { ["version"] = version.ToString(), ["linkId"] = linkId.ToString(), ["reason"] = "Wrong original", ["storagePath"] = "invalidPath", ["category"] = "Contract" }, "/Account/Login");
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/Error/Code403", response.Headers.Location!.ToString());
        }
        using var verify = Server!.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsNull((await db.AttachmentLinks.SingleAsync(item => item.Id == linkId)).RemovedAt);
    }
}
