using System.Net;
using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PurchaseContractAmendmentTests : TestBase
{
    [TestMethod]
    public async Task LegacyOperationsRequireASeparateGrantAndKeepTheirBusinessValidation()
    {
        await LoginAsAdmin();
        Guid contractId;
        Guid attachmentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.Email == TestBootstrapAdministrator.Email);
            var contract = new PurchaseContract
            {
                ContractNo = $"HTTP-AMEND-{Guid.NewGuid():N}", Name = "Correction test",
                Currency = "CNY", ContractAmount = 100m, SignedAt = DateTime.UtcNow.Date,
                PaymentTerms = "不得执行实际付款", Status = PurchaseContractStatus.Active,
                CreatedById = admin.Id,
                Project = new Project
                {
                    Code = $"AMEND-{Guid.NewGuid():N}"[..20], Name = "Amendment project", Currency = "CNY",
                    Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, ManagerId = admin.Id,
                    OwningCompanyEntity = new CompanyEntity { CompanyName = "Amendment company", EntityCode = $"AMEND-{Guid.NewGuid():N}", CanOwnProjects = true },
                    Customer = new Customer { Code = $"AMEND-{Guid.NewGuid():N}", LegalName = "Test customer", CompanyEntity = new CompanyEntity { CompanyName = "Test customer", EntityCode = $"AMEND-{Guid.NewGuid():N}", CanBeCustomer = true } }
                },
                Supplier = new Supplier { Code = $"AMEND-{Guid.NewGuid():N}", LegalName = "Test supplier", IsActive = true }
            };
            db.PurchaseContracts.Add(contract);
            await db.SaveChangesAsync();
            contractId = contract.Id;
            var attachment = new Attachment
            {
                StoragePath = $"business-attachments/{admin.Id}/test-contract.pdf",
                OriginalFileName = "test-contract.pdf", Size = 10, Sha256 = new string('a', 64),
                StorageArea = AttachmentStorageArea.Vault, UploadedById = admin.Id
            };
            db.Attachments.Add(attachment);
            db.AttachmentLinks.AddRange(
                new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseContract,
                    OwnerId = contract.Id.ToString(), Category = AttachmentCategory.General },
                new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseContract,
                    OwnerId = contract.Id.ToString(), Category = AttachmentCategory.Contract });
            await db.SaveChangesAsync();
            attachmentId = attachment.Id;
        }
        var index = await Http.GetAsync("/PurchaseContracts/Index");
        Assert.AreEqual(HttpStatusCode.OK, index.StatusCode);
        Assert.Contains("Correction test", await index.Content.ReadAsStringAsync());
        var indexHtml = await index.Content.ReadAsStringAsync();
        var match = System.Text.RegularExpressions.Regex.Match(indexHtml, "href=\"([^\"]*PurchaseContracts/Details/[^\"]+)\"");
        Assert.IsTrue(match.Success, "Contract details link should be rendered on the index.");
        Assert.Contains(contractId.ToString(), match.Groups[1].Value);
        var details = await Http.GetAsync(match.Groups[1].Value);
        var otherIndex = await Http.GetAsync("/PurchaseContracts/Create");
        Assert.AreEqual(HttpStatusCode.OK, otherIndex.StatusCode);
        using (var verify = Server!.Services.CreateScope())
        {
            var context = verify.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var found = await context.PurchaseContracts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == contractId);
            Assert.IsNotNull(found);
            Assert.AreEqual(contractId, found.Id);
        }
        Assert.AreEqual(HttpStatusCode.OK, details.StatusCode, $"Generated route: {match.Groups[1].Value}");
        var detailsHtml = await details.Content.ReadAsStringAsync();
        Assert.Contains("test-contract.pdf", detailsHtml);
        Assert.Contains("付款与交付顺序", detailsHtml);
        Assert.DoesNotContain("/PurchaseContracts/ClassifyPaymentTiming/", detailsHtml);
        foreach (var action in LegacyActions)
        {
            var denied = await PostForm($"/PurchaseContracts/{action}/{contractId}", ValidCorrectionRequest(), "/Account/Login");
            Assert.AreEqual(HttpStatusCode.Found, denied.StatusCode, action);
            AssertRedirect(denied, "/Error/Code403", exact: false);
        }

        const string roleName = "Legacy Contract Corrector";
        var roleResponse = await PostForm("/Roles/Create", new Dictionary<string, string> { ["RoleName"] = roleName });
        AssertRedirect(roleResponse, "/Roles/Details/", exact: false);
        await GrantCorrectionThroughRolesAsync(roleName);

        await Http.GetAsync("/Account/LogOff");
        var (email, password) = await RegisterAndLoginAsync();
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var corrector = await userManager.FindByEmailAsync(email);
            Assert.IsNotNull(corrector);
            Assert.IsTrue((await userManager.AddToRoleAsync(corrector, roleName)).Succeeded);
            Assert.IsFalse(await userManager.IsInRoleAsync(corrector, "Administrators"));
        }
        await Http.GetAsync("/Account/LogOff");
        await LoginAsAsync(email, password);

        var unconfirmed = await PostForm($"/PurchaseContracts/ClassifyContractAttachment/{contractId}",
            new Dictionary<string, string> { ["attachmentId"] = attachmentId.ToString() }, "/Account/Login");
        Assert.AreEqual(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        Assert.Contains("Review the original signed contract", await unconfirmed.Content.ReadAsStringAsync());

        foreach (var action in LegacyActions.Where(action => action != "ClassifyContractAttachment"))
        {
            var request = ValidCorrectionRequest();
            request["reason"] = "";
            var response = await PostForm($"/PurchaseContracts/{action}/{contractId}", request, "/Account/Login");
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, action);
        }
    }

    private static readonly string[] LegacyActions = ["ClassifyPaymentTiming", "AmendPaymentTerms", "ClassifyContractAttachment"];

    private static Dictionary<string, string> ValidCorrectionRequest() => new()
    {
        ["version"] = "1",
        ["attachmentId"] = Guid.NewGuid().ToString(),
        ["reason"] = "Verified signed correction",
        ["newTerms"] = "Payment after acceptance",
        ["timing"] = nameof(ContractPaymentTiming.AfterAcceptance),
        ["confirmedSignedOriginal"] = "true"
    };

    private async Task GrantCorrectionThroughRolesAsync(string roleName)
    {
        // Submit the selected permissions through the actual role editor, preserving existing selections.
        using var scope = Server!.Services.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var role = await roleManager.FindByNameAsync(roleName);
        Assert.IsNotNull(role);
        var edit = await Http.GetAsync($"/Roles/Edit/{role.Id}");
        edit.EnsureSuccessStatusCode();
        Assert.Contains(AppPermissionNames.CanCorrectLegacyPurchaseContracts, await edit.Content.ReadAsStringAsync());

        var permissions = (await roleManager.GetClaimsAsync(role))
            .Where(claim => claim.Type == AppPermissions.Type).Select(claim => claim.Value).ToHashSet();
        Assert.IsTrue(permissions.Add(AppPermissionNames.CanCorrectLegacyPurchaseContracts));
        var form = new Dictionary<string, string> { ["Id"] = role.Id, ["RoleName"] = roleName };
        var i = 0;
        foreach (var key in permissions)
        {
            var permission = AppPermissions.GetAllPermissions().Single(item => item.Key == key);
            form[$"Claims[{i}].Key"] = key;
            form[$"Claims[{i}].Name"] = permission.Name;
            form[$"Claims[{i}].Description"] = permission.Description;
            form[$"Claims[{i}].IsSelected"] = "true";
            i++;
        }
        var grant = await PostForm($"/Roles/Edit/{role.Id}", form);
        AssertRedirect(grant, $"/Roles/Details/{role.Id}");
    }
}
