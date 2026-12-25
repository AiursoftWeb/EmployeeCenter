using System.Net.Http.Json;
using System.Text.Json;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Microsoft.AspNetCore.Identity;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ExpenseItemEvidenceFlowTests : TestBase
{
    [TestMethod]
    public async Task UploadingInvoiceEvidenceCreatesItemOwnedOcrDocumentsWithoutManualControls()
    {
        await LoginAsAdmin();
        Guid claimId; long itemId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var company = new CompanyEntity { CompanyName = "Evidence HTTP", EntityCode = "EVIDENCE-HTTP", CanOwnProjects = true };
            var project = new Project { Code = "EVIDENCE-PROJECT", Name = "Train project", Status = ProjectStatus.Active, CreatedById = actor.Id, OwningCompanyEntity = company, Customer = new Customer { Code = "EVIDENCE-CUSTOMER", LegalName = "Customer" } };
            var costObject = new CostObject { Code = "EVIDENCE-COST", Name = "Travel", CompanyEntity = company, Project = project }; project.CostObject = costObject;
            var claim = new ExpenseClaim { ClaimNo = "EVIDENCE-HTTP-1", Title = "Train journey", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName, CompanyEntity = company };
            var item = new ExpenseItem { ExpenseClaim = claim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date.AddDays(-1), CategoryCode = "Transport", Description = "Out and return", ReimbursableAmount = 146, OriginalAmount = 146, PaymentMethod = ExpensePaymentSourceCodes.EmployeePersonalAdvance, PaidById = actor.Id, PaidByDisplayName = actor.DisplayName, CostObject = costObject };
            item.TransportDetail = new ExpenseTransportDetail { Origin = "苏州", Destination = "上海", Mode = ExpenseTransportMode.HighSpeedRail };
            db.Add(item); await db.SaveChangesAsync(); claimId = claim.Id; itemId = item.Id;
        }
        var claimUrl = $"/ExpenseClaims/Details/{claimId}";
        var initialHtml = await Http.GetStringAsync(claimUrl);
        var uploadUrl = WebUtility.HtmlDecode(Regex.Match(initialHtml, "data-upload-url=\"([^\"]+)\"").Groups[1].Value);
        var path = await Upload(uploadUrl, "invoice.pdf");
        var registered = await Register(claimId, itemId, path, "invoice.pdf", AttachmentCategory.Invoice);
        Assert.AreEqual(HttpStatusCode.OK, registered.StatusCode, await registered.Content.ReadAsStringAsync());
        var invoiceId = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();

        var details = await Http.GetStringAsync($"/InvoiceDocuments/Details/{invoiceId}?targetItemId={itemId}");
        StringAssert.Contains(details, "Waiting for OCR");
        Assert.IsFalse(details.Contains("Manual Confirmation", StringComparison.Ordinal));
        Assert.IsFalse(details.Contains("Assign Invoice Coverage", StringComparison.Ordinal));
        using var verify = Server.Services.CreateScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var document = await verifyDb.InvoiceDocuments.SingleAsync(value => value.Id == invoiceId);
        Assert.AreEqual(itemId, document.ExpenseItemId);
        Assert.AreEqual(0, await verifyDb.InvoiceAllocations.CountAsync());
    }

    [TestMethod]
    public async Task ExpenseProjectOwnershipCanChangeOnlyBeforeSubmissionAndAllocationRoutesAreGone()
    {
        await LoginAsAdmin();
        Guid claimId; long itemId; int firstCostObjectId; int secondCostObjectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var company = new CompanyEntity { CompanyName = "Ownership HTTP", EntityCode = $"OWNERSHIP-{Guid.NewGuid():N}", CanOwnProjects = true };
            var customer = new Customer { Code = $"OWNERSHIP-CUSTOMER-{Guid.NewGuid():N}", LegalName = "Ownership customer", CompanyEntity = new CompanyEntity { CompanyName = "Ownership customer company", EntityCode = $"OWNERSHIP-COMPANY-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
            var firstProject = new Project { Code = $"OWN-A-{Guid.NewGuid():N}", Name = "First owner", Status = ProjectStatus.Active, CreatedById = actor.Id, OwningCompanyEntity = company, Customer = customer };
            var secondProject = new Project { Code = $"OWN-B-{Guid.NewGuid():N}", Name = "Second owner", Status = ProjectStatus.Active, CreatedById = actor.Id, OwningCompanyEntity = company, Customer = customer };
            var firstCostObject = new CostObject { Code = firstProject.Code, Name = firstProject.Name, CompanyEntity = company, Project = firstProject }; firstProject.CostObject = firstCostObject;
            var secondCostObject = new CostObject { Code = secondProject.Code, Name = secondProject.Name, CompanyEntity = company, Project = secondProject }; secondProject.CostObject = secondCostObject;
            var claim = new ExpenseClaim { ClaimNo = $"OWN-{Guid.NewGuid():N}", Title = "Ownership", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName, CompanyEntity = company, ClaimCurrency = "CNY" };
            var item = new ExpenseItem { ExpenseClaim = claim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Other", Description = "Owner", OriginalAmount = 10, ReimbursableAmount = 10, PaymentMethod = ExpensePaymentSourceCodes.EmployeePersonalAdvance, PaidById = actor.Id, CostObject = firstCostObject };
            db.AddRange(firstProject, secondProject, item); await db.SaveChangesAsync();
            claimId = claim.Id; itemId = item.Id; firstCostObjectId = firstCostObject.Id; secondCostObjectId = secondCostObject.Id;
        }
        var url = $"/ExpenseClaims/Details/{claimId}";
        var changed = await PostForm($"/ExpenseClaims/ChangeProject/{claimId}", new Dictionary<string, string>
        {
            ["ItemId"] = itemId.ToString(), ["CostObjectId"] = secondCostObjectId.ToString(), ["ItemVersion"] = "0"
        }, url);
        Assert.AreEqual(HttpStatusCode.Found, changed.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var item = await db.ExpenseItems.FindAsync(itemId);
            Assert.AreEqual(secondCostObjectId, item!.CostObjectId);
            Assert.AreEqual(0, await db.ExpenseCostAllocations.CountAsync(value => value.ExpenseItemId == itemId));
            (await db.ExpenseClaims.FindAsync(claimId))!.BusinessStatus = ExpenseClaimBusinessStatus.ProjectApproval;
            await db.SaveChangesAsync();
        }
        var immutable = await PostForm($"/ExpenseClaims/ChangeProject/{claimId}", new Dictionary<string, string>
        {
            ["ItemId"] = itemId.ToString(), ["CostObjectId"] = firstCostObjectId.ToString(), ["ItemVersion"] = "1"
        }, url);
        Assert.AreEqual(HttpStatusCode.Found, immutable.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(secondCostObjectId, (await db.ExpenseItems.FindAsync(itemId))!.CostObjectId);
        }
        Assert.AreEqual(HttpStatusCode.Gone, (await PostForm($"/ExpenseClaims/AddAllocation/{claimId}", new Dictionary<string, string>(), url)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Gone, (await PostForm($"/ExpenseClaims/DeleteAllocation/{claimId}", new Dictionary<string, string>(), url)).StatusCode);
    }

    [TestMethod]
    public async Task ExistingFileSelectionAssignsHistoricalFilesAndClaimLevelChangesAreDisabled()
    {
        await LoginAsAdmin(); Guid claimId; long itemId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>(); var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var claim = new ExpenseClaim { ClaimNo = "EVIDENCE-LEGACY", Title = "Historical file", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName };
            var item = new ExpenseItem { ExpenseClaim = claim, Sequence = 1, CategoryCode = "Transport", Description = "Train", OriginalAmount = 146, ReimbursableAmount = 146 };
            db.Add(item); await db.SaveChangesAsync(); claimId = claim.Id; itemId = item.Id;
        }
        var url = $"/ExpenseClaims/Details/{claimId}";
        var html = await Http.GetStringAsync(url);
        var uploadUrl = WebUtility.HtmlDecode(Regex.Match(html, "data-upload-url=\"([^\"]+)\"").Groups[1].Value);
        var path = await Upload(uploadUrl, "legacy.pdf");
        using (var disabled = await PostForm($"/ExpenseClaims/AddAttachment/{claimId}", new Dictionary<string, string> { ["StoragePath"] = path, ["Category"] = "General" }, url))
        {
            Assert.AreEqual(HttpStatusCode.Gone, disabled.StatusCode);
        }
        long claimLink;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var attachment = new Attachment
            {
                StorageArea = AttachmentStorageArea.Vault,
                ScanStatus = AttachmentScanStatus.NotScanned,
                Size = 100,
                StoragePath = path, OriginalFileName = "legacy.pdf", Sha256 = $"legacy-{Guid.NewGuid():N}",
                UploadedById = actor.Id, UploadedByDisplayName = actor.DisplayName,
                Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.ExpenseClaim, OwnerId = claimId.ToString(), Category = AttachmentCategory.General, CreatedById = actor.Id, CreatedByDisplayName = actor.DisplayName } }
            };
            db.Attachments.Add(attachment); await db.SaveChangesAsync();
            claimLink = attachment.Links.Single().Id;
        }
        var common = await Http.GetStringAsync(url); Assert.IsTrue(common.LastIndexOf("legacy.pdf", StringComparison.Ordinal) > common.IndexOf("id=\"legacy-unassigned-evidence\"", StringComparison.Ordinal));
        var linkResponse = await PostForm($"/ExpenseClaims/LinkEvidence/{claimId}", new Dictionary<string, string> { ["ExpenseItemId"] = itemId.ToString(), ["ClaimLinkIds"] = claimLink.ToString(), ["UseAsInvoice"] = "false" }, url);
        Assert.AreEqual(HttpStatusCode.Found, linkResponse.StatusCode, await linkResponse.Content.ReadAsStringAsync());
        StringAssert.Contains(linkResponse.Headers.Location!.OriginalString, $"#expense-item-{itemId}");
        var linkedPage = await Http.GetStringAsync(linkResponse.Headers.Location);
        var visibleError = Regex.Match(linkedPage, "<div class=\"alert alert-danger\">(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
        Assert.IsFalse(linkedPage.Contains("alert alert-danger", StringComparison.Ordinal), visibleError.Length == 0 ? linkedPage : visibleError);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(0, await db.InvoiceDocuments.CountAsync(value => value.ExpenseClaimId == claimId));
            Assert.IsNotNull(await db.ExpenseItemEvidenceLinks.SingleOrDefaultAsync(value => value.ExpenseItemId == itemId && value.AttachmentLinkId == claimLink && value.RemovedAt == null));
        }
        await PostForm($"/ExpenseClaims/UnlinkEvidence/{claimId}", new Dictionary<string, string> { ["expenseItemId"] = itemId.ToString(), ["claimLinkId"] = claimLink.ToString() }, url);
        using (var blocked = await PostForm($"/ExpenseClaims/RemoveCommonEvidence/{claimId}", new Dictionary<string, string> { ["claimLinkId"] = claimLink.ToString() }, url))
        {
            Assert.AreEqual(HttpStatusCode.Gone, blocked.StatusCode);
        }
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.IsNotNull((await db.AttachmentLinks.FindAsync(claimLink))!.RemovedAt);
            Assert.IsNotNull((await db.Attachments.SingleAsync(value => value.Links.Any(link => link.Id == claimLink))).DeletedAt);
            Assert.AreEqual(0, (await ExpenseInvoiceCompliance.EvaluateAsync(db, claimId)).InvalidAttachmentIds.Count);
        }
        var historical = await Http.GetStringAsync(url);
        Assert.IsFalse(historical.Contains("id=\"legacy-unassigned-evidence\"", StringComparison.Ordinal));
        var relink = await PostForm($"/ExpenseClaims/LinkEvidence/{claimId}", new Dictionary<string, string>
        {
            ["ExpenseItemId"] = itemId.ToString(), ["ClaimLinkIds"] = claimLink.ToString(), ["UseAsInvoice"] = "false"
        }, url);
        Assert.AreEqual(HttpStatusCode.Found, relink.StatusCode);
        var assigned = await Http.GetStringAsync(url);
        Assert.IsFalse(assigned.Contains("id=\"legacy-unassigned-evidence\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task DeletingItemRemovesItsExclusiveAutomaticInvoiceEvidence()
    {
        await LoginAsAdmin(); Guid claimId; long itemId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>(); var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var claim = new ExpenseClaim { ClaimNo = "EVIDENCE-DELETE", Title = "Delete item", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName };
            var item = new ExpenseItem { ExpenseClaim = claim, Sequence = 1, CategoryCode = "Transport", Description = "Train", OriginalAmount = 146, ReimbursableAmount = 146 };
            db.Add(item); await db.SaveChangesAsync(); claimId = claim.Id; itemId = item.Id;
        }
        var url = $"/ExpenseClaims/Details/{claimId}";
        var html = await Http.GetStringAsync(url);
        var uploadUrl = WebUtility.HtmlDecode(Regex.Match(html, "data-upload-url=\"([^\"]+)\"").Groups[1].Value);
        var path = await Upload(uploadUrl, "delete-item.pdf");
        var registered = await Register(claimId, itemId, path, "delete-item.pdf", AttachmentCategory.Invoice);
        var invoiceId = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();
        var response = await PostForm($"/ExpenseClaims/DeleteItem/{claimId}", new Dictionary<string, string> { ["itemId"] = itemId.ToString() }, url);
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.IsNotNull((await db.ExpenseItemEvidenceLinks.SingleAsync(value => value.ExpenseItemId == itemId)).RemovedAt);
            Assert.IsNotNull((await db.AttachmentLinks.SingleAsync(value => value.Attachment!.StoragePath == path)).RemovedAt);
            Assert.IsNotNull((await db.Attachments.SingleAsync(value => value.StoragePath == path)).DeletedAt);
            Assert.AreEqual(DocumentProcessingJobStatus.Cancelled, (await db.DocumentProcessingJobs.SingleAsync(value => value.InvoiceDocumentId == invoiceId)).Status);
        }
    }

    [TestMethod]
    public async Task UploadPreviewUsesServerKeywordAndFormatPolicyWithLocalizedChoices()
    {
        await LoginAsAdmin();
        Guid claimId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var claim = new ExpenseClaim { ClaimNo = $"PREVIEW-{Guid.NewGuid():N}"[..28], Title = "Filename preview", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName };
            claim.Items.Add(new ExpenseItem { Sequence = 1, CategoryCode = "Transport", Description = "Train", OriginalAmount = 146, ReimbursableAmount = 146 });
            db.Add(claim); await db.SaveChangesAsync(); claimId = claim.Id;
        }
        foreach (var culture in new[] { "en-GB", "zh-CN", "zh-TW", "zh-HK" })
        {
            await Http.GetAsync($"/Culture/Set?culture={culture}&returnUrl=/");
            var html = await Http.GetStringAsync($"/ExpenseClaims/Details/{claimId}");
            var json = Regex.Match(html, "<script type=\"application/json\" id=\"expense-evidence-messages\">(.*?)</script>", RegexOptions.Singleline);
            Assert.IsTrue(json.Success);
            using var doc = JsonDocument.Parse(json.Groups[1].Value);
            var policy = doc.RootElement.GetProperty("policy");
            Assert.AreEqual(ExpenseEvidenceFilePolicy.MaximumBytes, policy.GetProperty("maximumBytes").GetInt64());
            var rules = policy.GetProperty("rules").EnumerateArray().ToArray();
            Assert.AreEqual(ExpenseEvidenceFilePolicy.FilenameRules.Count, rules.Length);
            for (var index = 0; index < rules.Length; index++)
            {
                Assert.AreEqual((int)ExpenseEvidenceFilePolicy.FilenameRules[index].Category, rules[index].GetProperty("category").GetInt32());
                CollectionAssert.AreEqual(ExpenseEvidenceFilePolicy.FilenameRules[index].Keywords.ToArray(),
                    rules[index].GetProperty("keywords").EnumerateArray().Select(value => value.GetString()!).ToArray());
            }
            CollectionAssert.AreEqual(ExpenseEvidenceFilePolicy.InvoiceExtensions.ToArray(), policy.GetProperty("supportingExtensions").EnumerateArray().Select(value => value.GetString()!).ToArray());
            var categories = policy.GetProperty("categories").EnumerateArray().ToArray();
            CollectionAssert.AreEquivalent(ExpenseEvidenceFilePolicy.NewUploadCategories.Select(value => (int)value).ToArray(), categories.Select(value => value.GetProperty("value").GetInt32()).ToArray());
            var label = categories.Single(value => value.GetProperty("value").GetInt32() == (int)AttachmentCategory.Invoice).GetProperty("label").GetString();
            Assert.AreEqual(culture == "en-GB" ? "Invoice" : culture == "zh-CN" ? "发票" : "發票", label);
            var general = categories.Single(value => value.GetProperty("value").GetInt32() == (int)AttachmentCategory.General).GetProperty("label").GetString();
            Assert.AreEqual(culture == "en-GB" ? "Supporting evidence" : culture == "zh-CN" ? "证明材料" : "證明材料", general);
            var trip = categories.Single(value => value.GetProperty("value").GetInt32() == (int)AttachmentCategory.TripRecord).GetProperty("label").GetString();
            StringAssert.Contains(trip!, culture == "en-GB" ? "Trip record" : culture == "zh-CN" ? "行程记录" : "行程記錄");
            StringAssert.Contains(html, "data-evidence-confirm hidden");
            StringAssert.Contains(html, "data-existing-evidence-mode=\"invoice\"");
            StringAssert.Contains(html, "data-existing-evidence-mode=\"supporting\"");
            Assert.IsFalse(html.Contains("data-evidence-kind", StringComparison.Ordinal));
            Assert.IsFalse(html.Contains("data-evidence-add", StringComparison.Ordinal));
            StringAssert.Contains(WebUtility.HtmlDecode(html), "20 MB");
        }
    }

    [TestMethod]
    public async Task ExistingLegacyOfficeFileIsReadonlyButCannotBeRelinked()
    {
        await LoginAsAdmin(); Guid claimId; long itemId; long legacyLinkId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var claim = new ExpenseClaim { ClaimNo = $"LEGACY-OFFICE-{Guid.NewGuid():N}"[..28], Title = "Legacy office", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName };
            var item = new ExpenseItem { ExpenseClaim = claim, Sequence = 1, CategoryCode = "Other", Description = "Audit", OriginalAmount = 1, ReimbursableAmount = 1 };
            var attachment = new Attachment { StorageArea = AttachmentStorageArea.Vault, ScanStatus = AttachmentScanStatus.NotScanned, Size = 100, StoragePath = $"business-attachments/{actor.Id}/legacy-{Guid.NewGuid():N}.xlsx", OriginalFileName = "legacy.xlsx", Sha256 = new string('d', 64), UploadedById = actor.Id, UploadedByDisplayName = actor.DisplayName,
                Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.ExpenseClaim, OwnerId = claim.Id.ToString(), Category = AttachmentCategory.PaymentRecord, CreatedById = actor.Id, CreatedByDisplayName = actor.DisplayName } } };
            db.AddRange(item, attachment); await db.SaveChangesAsync(); claimId = claim.Id; itemId = item.Id; legacyLinkId = attachment.Links.Single().Id;
        }
        var url = $"/ExpenseClaims/Details/{claimId}";
        var html = await Http.GetStringAsync(url);
        StringAssert.Contains(html, "legacy.xlsx");
        var pickerStart = html.IndexOf($"id=\"existing-evidence-{itemId}-files\"", StringComparison.Ordinal);
        var pickerEnd = html.IndexOf("</select>", pickerStart, StringComparison.Ordinal);
        Assert.IsTrue(pickerStart >= 0 && pickerEnd > pickerStart);
        var pickerHtml = html[pickerStart..pickerEnd];
        Assert.IsFalse(pickerHtml.Contains($"value=\"{legacyLinkId}\"", StringComparison.Ordinal));
        var response = await PostForm($"/ExpenseClaims/LinkEvidence/{claimId}", new Dictionary<string, string> { ["ExpenseItemId"] = itemId.ToString(), ["ClaimLinkIds"] = legacyLinkId.ToString(), ["UseAsInvoice"] = "false" }, url);
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        var redirected = await Http.GetStringAsync(response.Headers.Location!);
        StringAssert.Contains(redirected, "Only current safe-format claim files can be linked to an expense item.");
        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsFalse(await verifyDb.ExpenseItemEvidenceLinks.AnyAsync(value => value.ExpenseItemId == itemId && value.AttachmentLinkId == legacyLinkId && value.RemovedAt == null));
        Assert.IsNull((await verifyDb.Attachments.SingleAsync(value => value.OriginalFileName == "legacy.xlsx")).DeletedAt);
    }

    [TestMethod]
    public async Task InvalidInvoiceSuffixReturnsFilenameCategoryAndFormatsWithoutRegistering()
    {
        await LoginAsAdmin();
        Guid claimId; long itemId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(value => value.Email == "admin@default.com");
            var claim = new ExpenseClaim { ClaimNo = $"FORMAT-{Guid.NewGuid():N}"[..28], Title = "Format validation", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName };
            var item = new ExpenseItem { ExpenseClaim = claim, Sequence = 1, CategoryCode = "Other", Description = "File test", OriginalAmount = 60, ReimbursableAmount = 60 };
            db.Add(item); await db.SaveChangesAsync(); claimId = claim.Id; itemId = item.Id;
        }
        var url = $"/ExpenseClaims/Details/{claimId}";
        var html = await Http.GetStringAsync(url);
        var uploadUrl = WebUtility.HtmlDecode(Regex.Match(html, "data-upload-url=\"([^\"]+)\"").Groups[1].Value);
        var rejectedUpload = await UploadResponse(uploadUrl, "invoice.zip");
        Assert.AreEqual(HttpStatusCode.BadRequest, rejectedUpload.StatusCode);
        foreach (var culture in new[] { "en-GB", "zh-CN", "zh-TW", "zh-HK" })
        {
            await Http.GetAsync($"/Culture/Set?culture={culture}&returnUrl=/");
            using var response = await Register(claimId, itemId, $"business-attachments/forged/invoice.zip", "invoice.zip", AttachmentCategory.Invoice);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual("invalidFormat", result.GetProperty("code").GetString());
            var message = result.GetProperty("error").GetString()!;
            StringAssert.Contains(message, "invoice.zip");
            StringAssert.Contains(message, ".zip");
            StringAssert.Contains(message, culture == "en-GB" ? "Invoice" : culture == "zh-CN" ? "发票" : "發票");
            StringAssert.Contains(message, "PDF, OFD, JPG, JPEG, PNG");
            Assert.IsFalse(message.Contains("DOCX", StringComparison.Ordinal));
            Assert.IsFalse(message.Contains("XLSX", StringComparison.Ordinal));
            Assert.IsFalse(message.Contains("ZIP", StringComparison.Ordinal));
            Assert.IsFalse(message.Contains("business-attachments", StringComparison.Ordinal));
        }
        using var verificationScope = Server!.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(0, await verificationDb.ExpenseItemEvidenceLinks.CountAsync(value => value.ExpenseItemId == itemId));
        Assert.AreEqual(0, await verificationDb.AttachmentLinks.CountAsync(value => value.OwnerId == claimId.ToString()));
    }

    private async Task<HttpResponseMessage> UploadResponse(string url, string name)
    {
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"%PDF-1.4 {Guid.NewGuid()}")), "file", name);
        return await Http.PostAsync(url, body);
    }
    private async Task<string> Upload(string url, string name)
    {
        using var response = await UploadResponse(url, name);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.TryGetProperty("Path", out var result) ? result.GetString()! : json.GetProperty("path").GetString()!;
    }
    private async Task<HttpResponseMessage> Register(Guid claimId, long itemId, string path, string name, AttachmentCategory category, bool csrf = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/ExpenseClaims/RegisterEvidence/{claimId}") { Content = JsonContent.Create(new { expenseItemId = itemId.ToString(), storagePath = path, originalFileName = name, category }) };
        if (csrf) request.Headers.Add("RequestVerificationToken", await GetAntiCsrfToken($"/ExpenseClaims/Details/{claimId}"));
        return await Http.SendAsync(request);
    }
    private async Task Submit(Guid claimId, string url)
    {
        long version;
        using (var scope = Server!.Services.CreateScope()) version = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().ExpenseClaims.FindAsync(claimId))!.Version;
        var response = await PostForm($"/ExpenseClaims/Submit/{claimId}", new Dictionary<string, string> { ["version"] = version.ToString() }, url);
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode, await response.Content.ReadAsStringAsync());
    }
    private static void AssertStructure(string html, long itemId)
    {
        StringAssert.Contains(html, $"id=\"expense-item-{itemId}\"");
        StringAssert.Contains(html, $"id=\"expense-evidence-panel-{itemId}\"");
        StringAssert.Contains(html, $"data-item-id=\"{itemId}\"");
        StringAssert.Contains(html, "data-expense-evidence-toggle");
        StringAssert.Contains(html, "aria-expanded=\"false\"");
        StringAssert.Contains(html, "Invoice coverage");
        StringAssert.Contains(html, "Supporting evidence");
        StringAssert.Contains(html, $"id=\"invoice-heading-{itemId}\"");
        StringAssert.Contains(html, $"id=\"supporting-heading-{itemId}\"");
        StringAssert.Contains(html, $"id=\"evidence-{itemId}-upload-files\"");
        StringAssert.Contains(html, $"id=\"existing-evidence-{itemId}-files\"");
        StringAssert.Contains(html, "Link existing claim files");
        Assert.IsFalse(html.Contains("Choose existing invoices", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("Choose existing supporting files", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("DOCX", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("XLSX", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("ZIP", StringComparison.Ordinal));
        StringAssert.Contains(html, "evidence-advanced-actions");
        Assert.AreEqual(1, Regex.Matches(html, $"id=\"evidence-{itemId}-upload-files\"").Count);
        Assert.AreEqual(1, Regex.Matches(html, $"id=\"existing-evidence-{itemId}-files\"").Count);
        var evidenceIds = Regex.Matches(html, "id=\"(evidence-[^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
        Assert.AreEqual(evidenceIds.Length, evidenceIds.Distinct().Count());
        var depth = 0;
        foreach (Match match in Regex.Matches(html, "<(/?)form(?:\\s|>)", RegexOptions.IgnoreCase))
        {
            depth += match.Groups[1].Value == "/" ? -1 : 1;
            Assert.IsTrue(depth is 0 or 1, "Forms must not nest.");
        }
        Assert.AreEqual(0, depth);
    }
}
