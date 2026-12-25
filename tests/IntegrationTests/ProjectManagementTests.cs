using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ProjectManagementTests : TestBase
{
    [TestMethod]
    public async Task AdminCanCreateCustomerAndProjectDraft()
    {
        await LoginAsAdmin();

        var customerResponse = await PostForm("/CompanyEntity/Create", new Dictionary<string, string>
        {
            ["CompanyName"] = "Customer One Co., Ltd.",
            ["CompanyNameEnglish"] = "Customer One",
            ["EntityCode"] = "TAX-CUSTOMER-001",
            ["CustomerCode"] = "CUSTOMER-001",
            ["CanBeCustomer"] = "true",
            ["IsActive"] = "true",
            ["BaseCurrency"] = "CNY"
        });
        Assert.AreEqual(HttpStatusCode.Found, customerResponse.StatusCode);

        int customerId;
        string adminId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            customerId = (await db.Customers.SingleAsync(customer => customer.Code == "CUSTOMER-001")).Id;
            adminId = (await db.Users.SingleAsync(user => user.UserName == "admin")).Id;
        }

        var projectResponse = await PostForm("/ProjectManagement/Create", new Dictionary<string, string>
        {
            ["Name"] = "Customer One AI Project",
            ["Type"] = ProjectType.AiAgentDevelopment.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["ManagerId"] = adminId,
            ["Currency"] = "cny",
            ["BudgetAmount"] = "100000"
        });
        Assert.AreEqual(HttpStatusCode.Found, projectResponse.StatusCode);

        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var project = await verifyDb.Projects
            .Include(item => item.CostObject)
            .Include(item => item.Members)
            .Include(item => item.StatusHistory)
            .SingleAsync(item => item.Name == "Customer One AI Project");
        StringAssert.Matches(project.Code, new Regex(@"^PRJ-\d{4}-0001$"));
        Assert.AreEqual(ProjectStatus.Draft, project.Status);
        Assert.AreEqual("CNY", project.Currency);
        Assert.AreEqual(100000m, project.BudgetAmount);
        Assert.AreEqual(project.Code, project.CostObject?.Code);
        Assert.HasCount(1, project.Members);
        Assert.AreEqual(ProjectMemberRole.Manager, project.Members.Single().Role);
        Assert.HasCount(1, project.StatusHistory);
        Assert.IsTrue(await verifyDb.AuditEntries.AnyAsync(entry =>
            entry.TargetType == "Project" && entry.TargetId == project.Code && entry.Action == "Created"));
        Assert.IsTrue(await verifyDb.OutboxMessages.AnyAsync(message => message.Type == "ProjectCreated"));
    }

    [TestMethod]
    public async Task ProjectCodesIncreaseWithoutChangingGitLabProjectsRoute()
    {
        await LoginAsAdmin();
        var gitLabProjectsResponse = await Http.GetAsync("/Projects/Index");
        Assert.AreEqual(HttpStatusCode.OK, gitLabProjectsResponse.StatusCode);

        int customerId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            customerId = (await db.Customers.SingleAsync(customer => customer.Code == Customer.InternalCustomerCode)).Id;
        }

        foreach (var name in new[] { "Internal Project A", "Internal Project B" })
        {
            var response = await PostForm("/ProjectManagement/Create", new Dictionary<string, string>
            {
                ["Name"] = name,
                ["Type"] = ProjectType.Internal.ToString(),
                ["CustomerId"] = customerId.ToString(),
                ["Currency"] = "CNY",
                ["BudgetAmount"] = "0"
            });
            Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        }

        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var codes = await verifyDb.Projects
            .Where(project => project.Name == "Internal Project A" || project.Name == "Internal Project B")
            .OrderBy(project => project.Code)
            .Select(project => project.Code)
            .ToListAsync();
        Assert.HasCount(2, codes);
        var firstSequence = int.Parse(codes[0][^4..]);
        var secondSequence = int.Parse(codes[1][^4..]);
        Assert.AreEqual(firstSequence + 1, secondSequence);
    }

    [TestMethod]
    public async Task NormalUserCannotCreateOrViewUnrelatedProject()
    {
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var customer = await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            var project = new Project
            {
                Code = "PRJ-2026-9999",
                Name = "Restricted Project",
                Type = ProjectType.Internal,
                CustomerId = customer.Id,
                CreatedById = admin.Id
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        await RegisterAndLoginAsync();
        var createResponse = await Http.GetAsync("/ProjectManagement/Create");
        AssertRedirect(createResponse, "/Error/Code403", exact: false);

        var detailsResponse = await Http.GetAsync($"/ProjectManagement/Details/{projectId}");
        Assert.AreEqual(HttpStatusCode.NotFound, detailsResponse.StatusCode);

        var indexResponse = await Http.GetAsync("/ProjectManagement/Index");
        Assert.AreEqual(HttpStatusCode.OK, indexResponse.StatusCode);
        var html = await indexResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Restricted Project", html);
    }

    [TestMethod]
    public async Task DraftWithoutCompanyAndManagerCannotBeActivated()
    {
        await LoginAsAdmin();
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var customer = await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            var project = new Project
            {
                Code = "PRJ-2026-9998",
                Name = "Incomplete Draft",
                Type = ProjectType.Internal,
                CustomerId = customer.Id,
                CreatedById = admin.Id
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        var response = await PostForm($"/ProjectManagement/ChangeStatus/{projectId}", new Dictionary<string, string>
        {
            ["status"] = ProjectStatus.Active.ToString()
        }, tokenUrl: $"/ProjectManagement/Details/{projectId}");
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);

        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var projectStatus = await verifyDb.Projects.Where(project => project.Id == projectId).Select(project => project.Status).SingleAsync();
        Assert.AreEqual(ProjectStatus.Draft, projectStatus);
    }

    [TestMethod]
    public async Task AdminCanCompleteDraftAndActivateIt()
    {
        await LoginAsAdmin();
        int projectId;
        int customerId;
        int companyEntityId;
        string adminId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var customer = await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var companyEntity = new CompanyEntity { CompanyName = "Project Owner Co.", EntityCode = "PROJECT-OWNER-001", CanOwnProjects = true };
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            var projectDraft = new Project
            {
                Code = "PRJ-2026-9997",
                Name = "Draft to Complete",
                Type = ProjectType.Internal,
                CustomerId = customer.Id,
                CreatedById = admin.Id
            };
            db.AddRange(companyEntity, projectDraft);
            await db.SaveChangesAsync();
            projectId = projectDraft.Id;
            customerId = customer.Id;
            companyEntityId = companyEntity.Id;
            adminId = admin.Id;
        }

        var editPage = await Http.GetAsync($"/ProjectManagement/Edit/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, editPage.StatusCode);
        long projectVersion;
        using (var versionScope = Server.Services.CreateScope())
        {
            var db = versionScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            projectVersion = await db.Projects.Where(item => item.Id == projectId).Select(item => item.Version).SingleAsync();
        }
        var editResponse = await PostForm("/ProjectManagement/Edit", new Dictionary<string, string>
        {
            ["Id"] = projectId.ToString(),
            ["Version"] = projectVersion.ToString(),
            ["Name"] = "Completed Draft",
            ["Type"] = ProjectType.Internal.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["OwningCompanyEntityId"] = companyEntityId.ToString(),
            ["ManagerId"] = adminId,
            ["Currency"] = "CNY",
            ["BudgetAmount"] = "5000"
        }, tokenUrl: $"/ProjectManagement/Edit/{projectId}");
        Assert.AreEqual(HttpStatusCode.Found, editResponse.StatusCode);

        var activateResponse = await PostForm($"/ProjectManagement/ChangeStatus/{projectId}", new Dictionary<string, string>
        {
            ["status"] = ProjectStatus.Active.ToString()
        }, tokenUrl: $"/ProjectManagement/Details/{projectId}");
        Assert.AreEqual(HttpStatusCode.Found, activateResponse.StatusCode);

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var project = await verifyDb.Projects.Include(item => item.Members).SingleAsync(item => item.Id == projectId);
        Assert.AreEqual(ProjectStatus.Active, project.Status);
        Assert.AreEqual("Completed Draft", project.Name);
        Assert.AreEqual(5000m, project.BudgetAmount);
        Assert.IsTrue(project.Members.Any(member => member.UserId == adminId && member.Role == ProjectMemberRole.Manager));
    }

    [TestMethod]
    public async Task ProjectCreatorCanEditOwnDraftWithoutAdminPermission()
    {
        var (email, _) = await RegisterAndLoginAsync();
        string userId;
        int customerId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var user = await db.Users.SingleAsync(item => item.Email == email);
            userId = user.Id;
            customerId = (await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode)).Id;
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = user.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanCreateProjects
            });
            await db.SaveChangesAsync();
        }

        await LoginAsAsync(email, "Test-Password-123");
        var createResponse = await PostForm("/ProjectManagement/Create", new Dictionary<string, string>
        {
            ["Name"] = "Creator Editable Draft",
            ["Type"] = ProjectType.Internal.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["Currency"] = "CNY",
            ["BudgetAmount"] = "0"
        });
        Assert.AreEqual(HttpStatusCode.Found, createResponse.StatusCode);

        int projectId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var project = await db.Projects.SingleAsync(item => item.CreatedById == userId && item.Name == "Creator Editable Draft");
            projectId = project.Id;
        }
        var editResponse = await Http.GetAsync($"/ProjectManagement/Edit/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, editResponse.StatusCode);
    }

    [TestMethod]
    public async Task ActiveProjectDetailsShowsOnlyAllowedLifecycleAndNonManagerMemberRoles()
    {
        await LoginAsAdmin();
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity
            {
                CompanyName = "Lifecycle UI Company",
                EntityCode = $"LIFE-{Guid.NewGuid():N}",
                CustomerCode = $"LIFE-C-{Guid.NewGuid():N}",
                CanOwnProjects = true,
                CanBeCustomer = true,
                IsActive = true
            };
            var customer = new Customer
            {
                CompanyEntity = company,
                Code = company.CustomerCode,
                LegalName = company.CompanyName,
                IsActive = true
            };
            var project = new Project
            {
                Code = $"PRJ-LIFE-{Guid.NewGuid():N}"[..20],
                Name = "Lifecycle UI Project",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                Customer = customer,
                OwningCompanyEntity = company,
                ManagerId = admin.Id,
                CreatedById = admin.Id,
                Currency = "CNY"
            };
            project.Members.Add(new ProjectMember
            {
                UserId = admin.Id,
                UserDisplayName = admin.DisplayName,
                Role = ProjectMemberRole.Manager
            });
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        var response = await Http.GetAsync($"/ProjectManagement/Details/{projectId}");
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var statusSelect = Regex.Match(html, @"<select name=""Status""[\s\S]*?</select>").Value;
        StringAssert.Contains(statusSelect, "value=\"OnHold\"");
        StringAssert.Contains(statusSelect, "value=\"Closing\"");
        Assert.DoesNotContain("value=\"Draft\"", statusSelect);
        Assert.DoesNotContain("value=\"Active\"", statusSelect);
        Assert.DoesNotContain("value=\"Closed\"", statusSelect);
        Assert.DoesNotContain("value=\"Cancelled\"", statusSelect);

        var roleSelect = Regex.Match(html, @"<select name=""Role""[\s\S]*?</select>").Value;
        StringAssert.Contains(roleSelect, "value=\"Member\"");
        StringAssert.Contains(roleSelect, "value=\"BusinessOwner\"");
        StringAssert.Contains(roleSelect, "value=\"FinanceObserver\"");
        Assert.DoesNotContain("value=\"Manager\"", roleSelect);
        StringAssert.Contains(html, "The project manager can only be changed from the project edit page.");
    }

    [TestMethod]
    public async Task AdminNodeUiShowsAllocationActionsAndRejectsForgedOverflow()
    {
        await LoginAsAdmin();
        int projectId;
        int editableNodeId;
        int referencedNodeId;
        long editableNodeVersion;
        long referencedNodeVersion;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var customer = await db.Customers.Include(item => item.CompanyEntity)
                .SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            customer.CompanyEntity!.CanOwnProjects = true;
            var project = new Project
            {
                Code = $"PRJ-NODE-{Guid.NewGuid():N}"[..20],
                Name = "Overallocated Node Project",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                CustomerId = customer.Id,
                OwningCompanyEntityId = customer.CompanyEntityId,
                ManagerId = admin.Id,
                CreatedById = admin.Id,
                Currency = "CNY"
            };
            var ten = new ProjectNode { Sequence = 1, Name = "Ten", ProgressWeight = 10m };
            var thirty = new ProjectNode { Sequence = 2, Name = "Thirty", ProgressWeight = 30m };
            var sixtyFive = new ProjectNode { Sequence = 3, Name = "Sixty five", ProgressWeight = 65m };
            project.Nodes.Add(ten);
            project.Nodes.Add(thirty);
            project.Nodes.Add(sixtyFive);
            var contract = new SalesContract
            {
                ContractNo = $"NODE-{Guid.NewGuid():N}"[..20],
                Name = "Node UI Contract",
                Project = project,
                SellerCompanyEntityId = customer.CompanyEntityId!.Value,
                CustomerId = customer.Id,
                Currency = "CNY",
                ContractAmount = 100m,
                SignedAt = DateTime.UtcNow,
                Status = SalesContractStatus.Active
            };
            var plan = new InvoicePlan
            {
                SalesContract = contract,
                Sequence = 1,
                StageName = "Referenced stage",
                ProjectNode = thirty,
                PlannedAmount = 100m,
                PlannedInvoiceDate = DateTime.UtcNow
            };
            db.AddRange(project, plan);
            await db.SaveChangesAsync();
            projectId = project.Id;
            editableNodeId = ten.Id;
            editableNodeVersion = ten.Version;
            referencedNodeId = thirty.Id;
            referencedNodeVersion = thirty.Version;
        }

        var details = await Http.GetAsync($"/ProjectManagement/Details/{projectId}");
        details.EnsureSuccessStatusCode();
        var html = await details.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Allocated planned share");
        StringAssert.Contains(html, "105.00%");
        StringAssert.Contains(html, "Remaining planned share");
        StringAssert.Contains(html, "Overallocated planned share");
        StringAssert.Contains(html, "Node planned share (%)");
        StringAssert.Contains(html, "not that the project is complete");
        StringAssert.Contains(html, "does not allocate budget or payments");
        StringAssert.Contains(html, "5.00%");
        StringAssert.Contains(html, $"/ProjectManagement/EditNode/{projectId}?nodeId={editableNodeId}");
        StringAssert.Contains(html, $"name=\"nodeId\" value=\"{referencedNodeId}\"");
        StringAssert.Contains(html, "Structure locked by active contract or invoice activity");
        StringAssert.Contains(html, "Edit Owner / Due Date");
        Assert.DoesNotContain("<form action=\"/ProjectManagement/AddNode", html);

        var edit = await Http.GetAsync($"/ProjectManagement/EditNode/{projectId}?nodeId={editableNodeId}");
        edit.EnsureSuccessStatusCode();
        var editHtml = await edit.Content.ReadAsStringAsync();
        StringAssert.Contains(editHtml, "Cancelled and Skipped nodes are excluded");
        StringAssert.Contains(editHtml, "Node planned share (%)");
        StringAssert.Contains(editHtml, "aria-describedby=\"node-planned-share-help\"");
        StringAssert.Contains(editHtml, "Overall completion is not calculated automatically");
        var lockedEdit = await Http.GetAsync($"/ProjectManagement/EditNode/{projectId}?nodeId={referencedNodeId}");
        lockedEdit.EnsureSuccessStatusCode();
        var lockedHtml = await lockedEdit.Content.ReadAsStringAsync();
        StringAssert.Contains(lockedHtml, "readonly");
        StringAssert.Contains(lockedHtml, "Change Reason");
        StringAssert.Contains(lockedHtml, "Node Name and Planned Share cannot be changed");
        StringAssert.Contains(lockedHtml, "does not allocate budget or payments");
        Assert.AreEqual(1, Regex.Matches(lockedHtml, "id=\"node-planned-share\"").Count);
        StringAssert.Contains(lockedHtml, "for=\"node-planned-share\"");

        var forgedLocked = await PostForm("/ProjectManagement/EditNode", new Dictionary<string, string>
        {
            ["ProjectId"] = projectId.ToString(),
            ["NodeId"] = referencedNodeId.ToString(),
            ["Version"] = referencedNodeVersion.ToString(),
            ["Sequence"] = "2",
            ["Name"] = "Forged locked name",
            ["ProgressWeight"] = "30",
            ["ChangeReason"] = "Attempt structural edit"
        }, tokenUrl: $"/ProjectManagement/EditNode/{projectId}?nodeId={referencedNodeId}");
        Assert.AreEqual(HttpStatusCode.OK, forgedLocked.StatusCode);
        var rejectedHtml = await forgedLocked.Content.ReadAsStringAsync();
        StringAssert.Contains(rejectedHtml, "Node Name and Progress Weight are locked");
        StringAssert.Contains(rejectedHtml, "name=\"Name\" value=\"Thirty\"");
        StringAssert.Contains(rejectedHtml, "name=\"ProgressWeight\" value=\"30\"");
        Assert.DoesNotContain("Forged locked name", rejectedHtml);

        var validOperational = await PostForm("/ProjectManagement/EditNode", new Dictionary<string, string>
        {
            ["ProjectId"] = projectId.ToString(),
            ["NodeId"] = referencedNodeId.ToString(),
            ["Version"] = referencedNodeVersion.ToString(),
            ["Sequence"] = "2",
            ["Name"] = "Thirty",
            ["OwnerId"] = string.Empty,
            ["PlannedEndDate"] = "2026-06-30",
            ["ProgressWeight"] = "30",
            ["ChangeReason"] = "Delivery timetable updated"
        }, tokenUrl: $"/ProjectManagement/EditNode/{projectId}?nodeId={referencedNodeId}");
        Assert.AreEqual(HttpStatusCode.Found, validOperational.StatusCode);

        var forgedOverflow = await PostForm($"/ProjectManagement/AddNode/{projectId}", new Dictionary<string, string>
        {
            ["Name"] = "Forged overflow",
            ["ProgressWeight"] = "1"
        }, tokenUrl: $"/ProjectManagement/Details/{projectId}");
        Assert.AreEqual(HttpStatusCode.Found, forgedOverflow.StatusCode);

        var deleteWithoutToken = await PostForm($"/ProjectManagement/DeleteNode/{projectId}", new Dictionary<string, string>
        {
            ["nodeId"] = editableNodeId.ToString(),
            ["version"] = editableNodeVersion.ToString()
        }, includeToken: false);
        Assert.AreEqual(HttpStatusCode.BadRequest, deleteWithoutToken.StatusCode);

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsFalse(await verifyDb.ProjectNodes.AnyAsync(item => item.ProjectId == projectId && item.Name == "Forged overflow"));
        Assert.AreEqual(105m, await verifyDb.ProjectNodes.Where(item => item.ProjectId == projectId).SumAsync(item => item.ProgressWeight));
        Assert.IsTrue(await verifyDb.ProjectNodes.AnyAsync(item => item.Id == editableNodeId));
        Assert.IsTrue(await verifyDb.ProjectNodes.AnyAsync(item => item.Id == referencedNodeId && item.Name == "Thirty" && item.ProgressWeight == 30m && item.PlannedEndDate == new DateTime(2026, 6, 30)));
        var operationalAudit = await verifyDb.AuditEntries.SingleAsync(item => item.TargetType == "ProjectNode" && item.TargetId == referencedNodeId.ToString() && item.Action == "NodeOperationalDetailsUpdated");
        StringAssert.Contains(operationalAudit.MetadataJson!, "Delivery timetable updated");
    }

    [TestMethod]
    [DataRow("en-GB", "Node planned share (%)", "Allocated planned share", "not that the project is complete", "does not allocate budget or payments")]
    [DataRow("zh-CN", "节点计划占比（%）", "已分配计划占比", "不代表项目已完成", "不用于分配预算或付款")]
    [DataRow("zh-TW", "節點計劃佔比（%）", "已分配計劃佔比", "不代表項目已完成", "不用於分配預算或付款")]
    [DataRow("zh-HK", "節點計劃佔比（%）", "已分配計劃佔比", "不代表項目已完成", "不用於分配預算或付款")]
    public async Task NodePlannedShareExplainsMeaningOnDetailsAndEditWithoutChangingData(
        string culture, string label, string allocatedLabel, string completionHelp, string financeHelp)
    {
        await LoginAsAdmin();
        int projectId;
        int nodeId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var customer = await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            var project = new Project
            {
                Code = $"PRJ-SHARE-{Guid.NewGuid():N}"[..20], Name = "Planned share help",
                Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Draft,
                CustomerId = customer.Id, CreatedById = admin.Id, ManagerId = admin.Id,
                Currency = "CNY", BudgetAmount = 2800m
            };
            var node = new ProjectNode { Sequence = 1, Name = "Equipment", ProgressWeight = 20m };
            project.Nodes.Add(node);
            project.Nodes.Add(new ProjectNode { Sequence = 2, Name = "Development", ProgressWeight = 50m });
            project.Nodes.Add(new ProjectNode { Sequence = 3, Name = "Release", ProgressWeight = 30m });
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
            nodeId = node.Id;
        }
        Assert.AreEqual(HttpStatusCode.Found,
            (await Http.GetAsync($"/Culture/Set?culture={culture}&returnUrl=/")).StatusCode);
        foreach (var route in new[]
                 {
                     $"/ProjectManagement/Details/{projectId}",
                     $"/ProjectManagement/EditNode/{projectId}?nodeId={nodeId}"
                 })
        {
            var response = await Http.GetAsync(route);
            response.EnsureSuccessStatusCode();
            var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            StringAssert.Contains(html, label);
            StringAssert.Contains(html, completionHelp);
            StringAssert.Contains(html, financeHelp);
            StringAssert.Contains(html, "aria-describedby=\"node-planned-share-help\"");
            Assert.AreEqual(1, Regex.Matches(html, "id=\"node-planned-share-help\"").Count);
            Assert.AreEqual(1, Regex.Matches(html, "id=\"node-planned-share\"").Count);
            StringAssert.Contains(html, "for=\"node-planned-share\"");
            StringAssert.Contains(html, "name=\"ProgressWeight\"");
            if (route.Contains("/Details/", StringComparison.Ordinal))
            {
                StringAssert.Contains(html, allocatedLabel);
                StringAssert.Contains(html, "100.00%");
                StringAssert.Contains(html, "id=\"node-planned-share\"");
                StringAssert.Contains(html, "max=\"0.00\"");
            }
        }
        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var unchanged = await verifyDb.Projects.Include(item => item.Nodes).SingleAsync(item => item.Id == projectId);
        Assert.AreEqual(ProjectStatus.Draft, unchanged.Status);
        Assert.AreEqual(2800m, unchanged.BudgetAmount);
        CollectionAssert.AreEqual(new[] { 20m, 50m, 30m }, unchanged.Nodes.OrderBy(item => item.Sequence).Select(item => item.ProgressWeight).ToArray());
        Assert.IsTrue(unchanged.Nodes.All(item => item.Status == ProjectNodeStatus.NotStarted && item.CompletionPercentage == 0m));
    }

    [TestMethod]
    public async Task NodeManagementRequiresAdministratorPermission()
    {
        var (email, password) = await RegisterAndLoginAsync();
        int projectId;
        int nodeId;
        long version;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var user = await db.Users.SingleAsync(item => item.Email == email);
            var customer = await db.Customers.SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var project = new Project
            {
                Code = $"PRJ-NO-NODE-{Guid.NewGuid():N}"[..20],
                Name = "No Node Administration",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                CustomerId = customer.Id,
                ManagerId = user.Id,
                CreatedById = user.Id,
                Currency = "CNY"
            };
            var node = new ProjectNode { Sequence = 1, Name = "Protected node", ProgressWeight = 50m };
            project.Nodes.Add(node);
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
            nodeId = node.Id;
            version = node.Version;
        }

        await LoginAsAsync(email, password);
        var details = await Http.GetAsync($"/ProjectManagement/Details/{projectId}");
        details.EnsureSuccessStatusCode();
        var html = await details.Content.ReadAsStringAsync();
        Assert.DoesNotContain($"/ProjectManagement/EditNode/{projectId}", html);
        Assert.DoesNotContain("/ProjectManagement/DeleteNode", html);

        AssertRedirect(await Http.GetAsync($"/ProjectManagement/EditNode/{projectId}?nodeId={nodeId}"), "/Error/Code403", exact: false);
        var delete = await PostForm($"/ProjectManagement/DeleteNode/{projectId}", new Dictionary<string, string>
        {
            ["nodeId"] = nodeId.ToString(),
            ["version"] = version.ToString()
        }, includeToken: false);
        AssertRedirect(delete, "/Error/Code403", exact: false);
    }

    [TestMethod]
    public async Task ExistingAdminReceivesCustomerManagementPermission()
    {
        using var scope = Server!.Services.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var role = await roleManager.FindByNameAsync("Administrators");
        Assert.IsNotNull(role);
        var claims = await roleManager.GetClaimsAsync(role);
        Assert.IsTrue(claims.Any(claim =>
            claim.Type == AppPermissions.Type && claim.Value == AppPermissionNames.CanManageCustomers));
    }

    [TestMethod]
    public async Task ActiveAdminSeesEditActionsAndLockedBusinessFields()
    {
        await LoginAsAdmin();
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var customer = await db.Customers.Include(item => item.CompanyEntity)
                .SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            customer.CompanyEntity!.CanOwnProjects = true;
            var project = new Project
            {
                Code = $"PRJ-ACTIVE-{Guid.NewGuid():N}"[..20],
                Name = "Editable Active Project",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                CustomerId = customer.Id,
                OwningCompanyEntityId = customer.CompanyEntityId,
                ManagerId = admin.Id,
                CreatedById = admin.Id,
                Currency = "CNY",
                BudgetAmount = 100,
                CostObject = new CostObject
                {
                    Code = $"COST-{Guid.NewGuid():N}"[..20],
                    Name = "Editable Active Project",
                    CompanyEntityId = customer.CompanyEntityId,
                    Currency = "CNY"
                }
            };
            project.Members.Add(new ProjectMember
            {
                UserId = admin.Id,
                UserDisplayName = admin.DisplayName,
                Role = ProjectMemberRole.Manager
            });
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectBudgets.Add(new ProjectBudget
            {
                ProjectId = project.Id,
                Amount = 100,
                Currency = "CNY",
                EffectiveFrom = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        var index = await Http.GetAsync("/ProjectManagement/Index");
        Assert.AreEqual(HttpStatusCode.OK, index.StatusCode);
        var indexHtml = await index.Content.ReadAsStringAsync();
        StringAssert.Contains(indexHtml, $"/ProjectManagement/Edit/{projectId}");

        var details = await Http.GetAsync($"/ProjectManagement/Details/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, details.StatusCode);
        StringAssert.Contains(await details.Content.ReadAsStringAsync(), $"/ProjectManagement/Edit/{projectId}");

        var edit = await Http.GetAsync($"/ProjectManagement/Edit/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, edit.StatusCode);
        var html = await edit.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Edit Project");
        StringAssert.Contains(html, "Project type is fixed after activation.");
        StringAssert.Contains(html, "Initial budget is fixed after activation. Use Project Finance for budget changes.");
        StringAssert.Contains(html, "Customer, owning company, and currency are locked because this project has downstream business or financial records.");
        StringAssert.Contains(html, "name=\"CustomerId\"");
        StringAssert.Contains(html, "disabled=\"disabled\"");
    }

    [TestMethod]
    public async Task ForgedLockedActiveFieldsAreRejectedWithoutDatabaseChanges()
    {
        await LoginAsAdmin();
        int projectId;
        int customerId;
        int ownerId;
        long version;
        string adminId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var customer = await db.Customers.Include(item => item.CompanyEntity)
                .SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            customer.CompanyEntity!.CanOwnProjects = true;
            var project = new Project
            {
                Code = $"PRJ-LOCK-{Guid.NewGuid():N}"[..20],
                Name = "Locked Active Project",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                CustomerId = customer.Id,
                OwningCompanyEntityId = customer.CompanyEntityId,
                ManagerId = admin.Id,
                CreatedById = admin.Id,
                Currency = "CNY",
                BudgetAmount = 100,
                CostObject = new CostObject
                {
                    Code = $"COST-{Guid.NewGuid():N}"[..20],
                    Name = "Locked Active Project",
                    CompanyEntityId = customer.CompanyEntityId,
                    Currency = "CNY"
                }
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectBudgets.Add(new ProjectBudget
            {
                ProjectId = project.Id,
                Amount = 100,
                Currency = "CNY",
                EffectiveFrom = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
            customerId = customer.Id;
            ownerId = customer.CompanyEntityId!.Value;
            adminId = admin.Id;
            version = project.Version;
        }

        var response = await PostForm("/ProjectManagement/Edit", new Dictionary<string, string>
        {
            ["Id"] = projectId.ToString(),
            ["Version"] = version.ToString(),
            ["Name"] = "Forged Rename",
            ["Type"] = ProjectType.Custom.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["OwningCompanyEntityId"] = ownerId.ToString(),
            ["ManagerId"] = adminId,
            ["Currency"] = "USD",
            ["BudgetAmount"] = "999"
        }, tokenUrl: $"/ProjectManagement/Edit/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Project Type");
        StringAssert.Contains(html, "Initial Budget");
        StringAssert.Contains(html, "Currency");

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var unchanged = await verifyDb.Projects.SingleAsync(item => item.Id == projectId);
        Assert.AreEqual("Locked Active Project", unchanged.Name);
        Assert.AreEqual(ProjectType.Internal, unchanged.Type);
        Assert.AreEqual("CNY", unchanged.Currency);
        Assert.AreEqual(100m, unchanged.BudgetAmount);
    }

    [TestMethod]
    public async Task OrdinaryActiveMemberDoesNotSeeOrUseEdit()
    {
        var (email, password) = await RegisterAndLoginAsync();
        int projectId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var user = await db.Users.SingleAsync(item => item.Email == email);
            var customer = await db.Customers.Include(item => item.CompanyEntity)
                .SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            var admin = await db.Users.SingleAsync(item => item.UserName == "admin");
            var project = new Project
            {
                Code = $"PRJ-MEMBER-{Guid.NewGuid():N}"[..20],
                Name = "Member Visible Active Project",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                CustomerId = customer.Id,
                OwningCompanyEntityId = customer.CompanyEntityId,
                ManagerId = admin.Id,
                CreatedById = admin.Id,
                Currency = "CNY"
            };
            project.Members.Add(new ProjectMember
            {
                UserId = user.Id,
                UserDisplayName = user.DisplayName,
                Role = ProjectMemberRole.Member
            });
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        await LoginAsAsync(email, password);
        var index = await Http.GetAsync("/ProjectManagement/Index");
        var indexHtml = await index.Content.ReadAsStringAsync();
        StringAssert.Contains(indexHtml, "Member Visible Active Project");
        Assert.DoesNotContain($"/ProjectManagement/Edit/{projectId}", indexHtml);

        var details = await Http.GetAsync($"/ProjectManagement/Details/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, details.StatusCode);
        Assert.DoesNotContain($"/ProjectManagement/Edit/{projectId}", await details.Content.ReadAsStringAsync());

        var edit = await Http.GetAsync($"/ProjectManagement/Edit/{projectId}");
        AssertRedirect(edit, "/Error/Code403", exact: false);
    }


    [TestMethod]
    public async Task ActiveManagerWithProjectPermissionSeesAndUsesEdit()
    {
        var (email, password) = await RegisterAndLoginAsync();
        int projectId;
        int customerId;
        int ownerId;
        long version;
        string managerId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var manager = await db.Users.SingleAsync(item => item.Email == email);
            var customer = await db.Customers.Include(item => item.CompanyEntity)
                .SingleAsync(item => item.Code == Customer.InternalCustomerCode);
            customer.CompanyEntity!.CanOwnProjects = true;
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = manager.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanCreateProjects
            });
            var project = new Project
            {
                Code = $"PRJ-MANAGER-{Guid.NewGuid():N}"[..20],
                Name = "Manager Editable Active Project",
                Type = ProjectType.Internal,
                Status = ProjectStatus.Active,
                CustomerId = customer.Id,
                OwningCompanyEntityId = customer.CompanyEntityId,
                ManagerId = manager.Id,
                CreatedById = "another-creator",
                Currency = "CNY",
                BudgetAmount = 100,
                CostObject = new CostObject
                {
                    Code = $"COST-{Guid.NewGuid():N}"[..20],
                    Name = "Manager Editable Active Project",
                    CompanyEntityId = customer.CompanyEntityId,
                    Currency = "CNY"
                }
            };
            project.Members.Add(new ProjectMember
            {
                UserId = manager.Id,
                UserDisplayName = manager.DisplayName,
                Role = ProjectMemberRole.Manager
            });
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
            customerId = customer.Id;
            ownerId = customer.CompanyEntityId!.Value;
            managerId = manager.Id;
            version = project.Version;
        }

        await LoginAsAsync(email, password);
        var index = await Http.GetAsync("/ProjectManagement/Index");
        StringAssert.Contains(await index.Content.ReadAsStringAsync(), $"/ProjectManagement/Edit/{projectId}");
        var details = await Http.GetAsync($"/ProjectManagement/Details/{projectId}");
        StringAssert.Contains(await details.Content.ReadAsStringAsync(), $"/ProjectManagement/Edit/{projectId}");

        var edit = await PostForm("/ProjectManagement/Edit", new Dictionary<string, string>
        {
            ["Id"] = projectId.ToString(),
            ["Version"] = version.ToString(),
            ["Name"] = "Manager Updated Active Project",
            ["Type"] = ProjectType.Internal.ToString(),
            ["CustomerId"] = customerId.ToString(),
            ["OwningCompanyEntityId"] = ownerId.ToString(),
            ["ManagerId"] = managerId,
            ["Currency"] = "CNY",
            ["BudgetAmount"] = "100",
            ["Description"] = "Operational update"
        }, tokenUrl: $"/ProjectManagement/Edit/{projectId}");
        Assert.AreEqual(HttpStatusCode.Found, edit.StatusCode);

        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var updated = await verifyDb.Projects.SingleAsync(item => item.Id == projectId);
        Assert.AreEqual("Manager Updated Active Project", updated.Name);
        Assert.AreEqual("Operational update", updated.Description);
    }

}
