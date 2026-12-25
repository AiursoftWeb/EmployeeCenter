using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class SupplierCreationTests : TestBase
{
    [TestMethod]
    [DataRow("en-GB", "A supplier with this code already exists.")]
    [DataRow("zh-CN", "该供应商编码已存在")]
    [DataRow("zh-TW", "該供應商編碼已存在")]
    [DataRow("zh-HK", "該供應商編碼已存在")]
    public async Task DuplicateCodeShowsLocalizedErrorAndPreservesInputWithoutChangingSupplier(string culture, string error)
    {
        await LoginAsAdmin();
        var code = "SUP-" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.Suppliers.Add(new Supplier
            {
                Code = code, LegalName = "Existing legal name", BankAccount = "ORIGINAL-ACCOUNT"
            });
            await db.SaveChangesAsync();
        }
        Assert.AreEqual(HttpStatusCode.Found,
            (await Http.GetAsync($"/Culture/Set?culture={culture}&returnUrl=/")).StatusCode);
        var form = new Dictionary<string, string>
        {
            ["Code"] = "  " + code.ToLowerInvariant() + "  ", ["LegalName"] = "Unsaved replacement",
            ["ShortName"] = "Input short name", ["TaxIdentifier"] = "INPUT-TAX",
            ["ContactName"] = "Input contact", ["ContactInfo"] = "input@example.com",
            ["BankName"] = "Input bank", ["BankAccount"] = "TEST-ONLY-UNSAVED-5678",
            ["BankAccountName"] = "Input account holder"
        };
        var response = await PostForm("/Suppliers/Create", form, "/Suppliers/Index");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        StringAssert.Contains(html, error);
        StringAssert.Contains(html, "data-valmsg-for=\"Code\"");
        StringAssert.Contains(html, "Existing legal name");
        Assert.DoesNotContain("An error occurred while saving the entity changes", html);
        Assert.DoesNotContain("UNIQUE constraint", html);
        Assert.DoesNotContain("ORIGINAL-ACCOUNT", html);
        foreach (var (field, value) in form.Where(item => item.Key != "__RequestVerificationToken"))
        {
            var input = Regex.Match(html, $"<input(?=[^>]*name=\"{field}\")[^>]*>").Value;
            StringAssert.Contains(input, $"value=\"{value}\"", field);
        }
        AssertRedirect(await Http.GetAsync("/Suppliers/Create"), "/Suppliers");
        var fresh = await (await Http.GetAsync("/Suppliers/Index")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("TEST-ONLY-UNSAVED-5678", fresh);

        using var verifyScope = Server!.Services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var supplier = await verify.Suppliers.SingleAsync(item => item.Code == code);
        Assert.AreEqual(1, await verify.Suppliers.CountAsync(item => item.Code == code));
        Assert.AreEqual(code, supplier.Code);
        Assert.AreEqual("Existing legal name", supplier.LegalName);
        Assert.AreEqual("ORIGINAL-ACCOUNT", supplier.BankAccount);
        Assert.AreEqual(0, await verify.AuditEntries.CountAsync(item => item.TargetType == "Supplier" && item.AfterJson != null && item.AfterJson.Contains(code)));
        Assert.AreEqual(0, await verify.OutboxMessages.CountAsync(item => item.Type == "SupplierCreated" && item.PayloadJson.Contains(code)));
    }

    [TestMethod]
    public async Task SuccessfulCreateRedirectsOnceAndDuplicateResubmissionDoesNotCreateAnotherSupplier()
    {
        var (email, password) = await RegisterAndLoginAsync();
        using (var scope = Server!.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await users.FindByEmailAsync(email);
            Assert.IsTrue((await users.AddClaimAsync(user!, new Claim(AppPermissions.Type, AppPermissionNames.CanManageSuppliers))).Succeeded);
        }
        await LoginAsAsync(email, password);
        await Http.GetAsync("/Culture/Set?culture=zh-CN&returnUrl=/");
        var form = new Dictionary<string, string> { ["Code"] = "  sup-created  ", ["LegalName"] = "Created supplier" };
        AssertRedirect(await PostForm("/Suppliers/Create", form, "/Suppliers/Index"), "/Suppliers");
        var firstGet = await (await Http.GetAsync("/Suppliers/Index")).Content.ReadAsStringAsync();
        StringAssert.Contains(System.Net.WebUtility.HtmlDecode(firstGet), "供应商已创建成功，无需重复提交");
        var nextGet = await (await Http.GetAsync("/Suppliers/Index")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("供应商已创建成功，无需重复提交", System.Net.WebUtility.HtmlDecode(nextGet));
        var duplicate = await PostForm("/Suppliers/Create", form, "/Suppliers/Index");
        Assert.AreEqual(HttpStatusCode.OK, duplicate.StatusCode);
        StringAssert.Contains(System.Net.WebUtility.HtmlDecode(await duplicate.Content.ReadAsStringAsync()), "该供应商编码已存在");
        using var verifyScope = Server!.Services.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.AreEqual(1, await db.Suppliers.CountAsync(item => item.Code == "SUP-CREATED"));
        Assert.AreEqual("Created supplier", (await db.Suppliers.SingleAsync(item => item.Code == "SUP-CREATED")).LegalName);
        Assert.AreEqual(1, await db.AuditEntries.CountAsync(item => item.TargetType == "Supplier" && item.Action == "Created" && item.AfterJson != null && item.AfterJson.Contains("SUP-CREATED")));
        Assert.AreEqual(1, await db.OutboxMessages.CountAsync(item => item.Type == "SupplierCreated" && item.PayloadJson.Contains("SUP-CREATED")));
    }

    [TestMethod]
    public async Task InvalidFormRetainsInputAndCreatesNoSupplier()
    {
        await LoginAsAdmin();
        await Http.GetAsync("/Culture/Set?culture=zh-CN&returnUrl=/");
        var code = new string('X', 31);
        var response = await PostForm("/Suppliers/Create", new()
        {
            ["Code"] = code, ["LegalName"] = "", ["ContactInfo"] = "retained@example.com"
        }, "/Suppliers/Index");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        StringAssert.Contains(html, "请检查并更正供应商资料后重新提交");
        StringAssert.Contains(html, code);
        StringAssert.Contains(html, "retained@example.com");
        using var scope = Server!.Services.CreateScope();
        Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().Suppliers.CountAsync(item => item.Code == code));
    }

    [TestMethod]
    public async Task CreateRemainsPermissionAndAntiforgeryProtected()
    {
        await RegisterAndLoginAsync();
        AssertRedirect(await Http.GetAsync("/Suppliers/Create"), "/Error/Code403", exact: false);
        AssertRedirect(await PostForm("/Suppliers/Create", new() { ["Code"] = "DENIED", ["LegalName"] = "Denied" }, includeToken: false),
            "/Error/Code403", exact: false);
        await LoginAsAdmin();
        Assert.AreEqual(HttpStatusCode.BadRequest,
            (await PostForm("/Suppliers/Create", new() { ["Code"] = "NO-TOKEN", ["LegalName"] = "No token" }, includeToken: false)).StatusCode);
        using var scope = Server!.Services.CreateScope();
        Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().Suppliers.CountAsync(item => item.Code == "DENIED" || item.Code == "NO-TOKEN"));
    }
}
