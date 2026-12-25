using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ProjectManagementViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class ProjectManagementController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    ProjectQueryService queryService,
    ProjectNodePolicyService nodePolicyService,
    ProjectApplicationService applicationService,
    CurrencyService currencyService) : Controller
{
    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Business Projects",
        CascadedLinksIcon = "briefcase-business",
        CascadedLinksOrder = 2,
        LinkText = "Business Projects",
        LinkOrder = 1)]
    [FinancePageTitle("Business Projects")]
    public async Task<IActionResult> Index()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canViewAll =
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded ||
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        var canCreate = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanCreateProjects)).Succeeded;
        var canAdminister = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        var projects = await queryService.AccessibleProjects(user.Id, canViewAll)
            .Include(project => project.Customer)
            .Include(project => project.Manager)
            .OrderByDescending(project => project.CreationTime)
            .ToListAsync();

        var editableProjectIds = canCreate || canAdminister
            ? (await queryService.EditableProjects(user.Id, canAdminister)
                .Select(project => project.Id)
                .ToListAsync()).ToHashSet()
            : [];

        return this.StackView(new ProjectIndexViewModel
        {
            Projects = projects,
            EditableProjectIds = editableProjectIds,
            CanCreate = canCreate
        });
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanCreateProjects)]
    [FinancePageTitle("Create Business Project")]
    public async Task<IActionResult> Create(int? sourceRequirementId)
    {
        var model = new ProjectEditorViewModel { SourceRequirementId = sourceRequirementId };
        if (sourceRequirementId.HasValue)
        {
            var requirement = await dbContext.Requirements.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == sourceRequirementId);
            if (requirement == null) return NotFound();
            if (requirement.ProjectId.HasValue)
            {
                return RedirectToAction(nameof(Details), new { id = requirement.ProjectId.Value });
            }
            if (requirement.Status != RequirementStatus.Approved)
            {
                return BadRequest("Only approved requirements can create projects.");
            }
            model.Name = requirement.Title;
            model.Description = requirement.Content;
        }
        await PopulateEditorOptionsAsync(model);
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanCreateProjects)]
    [FinancePageTitle("Create Business Project")]
    public async Task<IActionResult> Create(ProjectEditorViewModel model)
    {
        if (!ModelState.IsValid)
        {
            await PopulateEditorOptionsAsync(model);
            return this.StackView(model);
        }

        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            var project = await applicationService.CreateDraftAsync(model, user);
            return RedirectToAction(nameof(Details), new { id = project.Id });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The source requirement changed while the project was being created. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await PopulateEditorOptionsAsync(model);
            return this.StackView(model);
        }
    }

    [HttpGet]
    [FinancePageTitle("Edit Project")]
    public async Task<IActionResult> Edit(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canAdminister = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        var canCreate = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanCreateProjects)).Succeeded;
        if (!canCreate && !canAdminister) return Forbid();
        if (!await queryService.CanEditAsync(id, user.Id, canAdminister)) return NotFound();

        var project = await dbContext.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
        if (project == null) return NotFound();
        var canEditStructuralFields = project.Status == ProjectStatus.Draft ||
            !await queryService.HasDownstreamBusinessDataAsync(project.Id);

        var model = new ProjectEditorViewModel
        {
            Id = project.Id,
            Version = project.Version,
            Status = project.Status,
            CanEditStructuralFields = canEditStructuralFields,
            CanEditInitialBudget = project.Status == ProjectStatus.Draft,
            Name = project.Name,
            Type = project.Type,
            CustomerId = project.CustomerId,
            OwningCompanyEntityId = project.OwningCompanyEntityId,
            ManagerId = project.ManagerId,
            Currency = project.Currency,
            BudgetAmount = project.BudgetAmount,
            PlannedStartDate = project.PlannedStartDate,
            PlannedEndDate = project.PlannedEndDate,
            Description = project.Description,
            PageTitle = project.Status == ProjectStatus.Draft ? "Edit Project Draft" : "Edit Project"
        };
        await PopulateEditorOptionsAsync(model);
        return this.StackView(model, "Create");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [FinancePageTitle("Edit Project")]
    public async Task<IActionResult> Edit(ProjectEditorViewModel model)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canAdminister = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        var canCreate = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanCreateProjects)).Succeeded;
        if (!canCreate && !canAdminister) return Forbid();
        if (!model.Id.HasValue || !await queryService.CanEditAsync(model.Id.Value, user.Id, canAdminister)) return NotFound();

        if (!ModelState.IsValid)
        {
            await RefreshEditorStateAsync(model);
            await PopulateEditorOptionsAsync(model);
            return this.StackView(model, "Create");
        }
        try
        {
            await applicationService.UpdateAsync(model, user);
            return RedirectToAction(nameof(Details), new { id = model.Id });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            ModelState.AddModelError(string.Empty, "The project was changed by another user. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
        }

        await RefreshEditorStateAsync(model);
        await PopulateEditorOptionsAsync(model);
        return this.StackView(model, "Create");
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var canViewAll =
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded ||
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        if (!await queryService.CanAccessAsync(id, user.Id, canViewAll)) return NotFound();

        var project = await dbContext.Projects
            .AsNoTracking()
            .Include(item => item.Customer)
            .Include(item => item.OwningCompanyEntity)
            .Include(item => item.Manager)
            .Include(item => item.Members).ThenInclude(member => member.User)
            .Include(item => item.Nodes).ThenInclude(node => node.Owner)
            .Include(item => item.Requirements)
            .Include(item => item.StatusHistory)
            .SingleAsync(item => item.Id == id);
        var canAdminister = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        var canCreate = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanCreateProjects)).Succeeded;
        var canManageMembers = canAdminister ||
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageProjectMembers)).Succeeded;
        var canEdit = (canCreate || canAdminister) &&
            await queryService.CanEditAsync(project.Id, user.Id, canAdminister);
        var canAdministerNodes = canAdminister && project.Status is not ProjectStatus.Closed and not ProjectStatus.Cancelled;
        var allocatedNodeWeight = project.Nodes
            .Where(node => node.Status is not ProjectNodeStatus.Cancelled and not ProjectNodeStatus.Skipped)
            .Sum(node => node.ProgressWeight);
        var nodePolicies = await nodePolicyService.GetForProjectAsync(project.Id);

        return this.StackView(new ProjectDetailsViewModel
        {
            Project = project,
            CanAdminister = canAdminister,
            CanManageNodes = canAdministerNodes,
            CanEdit = canEdit,
            CanManageMembers = canManageMembers,
            AllocatedNodeWeight = allocatedNodeWeight,
            NodePolicies = nodePolicies,
            Users = canManageMembers || canAdministerNodes
                ? await userManager.Users.AsNoTracking().OrderBy(item => item.DisplayName).ToListAsync()
                : [],
            AllowedStatusTransitions = canAdminister
                ? ProjectLifecycle.GetAllowedTransitions(project.Status)
                : [],
            AssignableMemberRoles = canManageMembers
                ? [ProjectMemberRole.Member, ProjectMemberRole.BusinessOwner, ProjectMemberRole.FinanceObserver]
                : [],
            PageTitle = project.Name
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanAdministerProjects)]
    public async Task<IActionResult> ChangeStatus(int id, ChangeProjectStatusViewModel model)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!ModelState.IsValid)
        {
            TempData["ProjectError"] = "Enter a valid lifecycle change reason of at most 500 characters.";
            return RedirectToAction(nameof(Details), new { id });
        }
        try
        {
            await applicationService.ChangeStatusAsync(id, model.Status, user, model.Reason);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The project status changed concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            TempData["ProjectError"] = ex.Message;
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddMember(int id, AddProjectMemberViewModel model)
    {
        var canAdminister = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        var canManageMembers = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageProjectMembers)).Succeeded;
        if (!canAdminister && !canManageMembers) return Forbid();
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null) return Unauthorized();
        if (!canAdminister && !await queryService.CanAccessAsync(id, currentUser.Id, false)) return NotFound();

        var member = await userManager.FindByIdAsync(model.UserId);
        if (member == null) return BadRequest("Select an existing user.");
        try
        {
            await applicationService.AddMemberAsync(id, member, model.Role, currentUser);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateException)
        {
            return Conflict("The project member was updated concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            TempData["ProjectError"] = ex.Message;
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanAdministerProjects)]
    public async Task<IActionResult> AddNode(int id, AddProjectNodeViewModel model)
    {
        if (!ModelState.IsValid)
        {
            TempData["ProjectError"] = "Enter valid project node information.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await applicationService.AddNodeAsync(id, model, user);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            TempData["ProjectError"] = "The project node collection changed concurrently. Reload and try again.";
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (DbUpdateException)
        {
            TempData["ProjectError"] = "The project node sequence changed concurrently. Reload and try again.";
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (InvalidOperationException ex)
        {
            TempData["ProjectError"] = ex.Message;
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanAdministerProjects)]
    public async Task<IActionResult> EditNode(int id, int nodeId)
    {
        var node = await dbContext.ProjectNodes.AsNoTracking()
            .Include(item => item.Project)
            .SingleOrDefaultAsync(item => item.Id == nodeId && item.ProjectId == id);
        if (node == null) return NotFound();
        var policy = await nodePolicyService.GetAsync(id, nodeId);
        if (policy.IsReadOnly)
        {
            TempData["ProjectError"] = policy.Explanation;
            return RedirectToAction(nameof(Details), new { id });
        }

        var model = new EditProjectNodeViewModel
        {
            ProjectId = id,
            NodeId = node.Id,
            Version = node.Version,
            Sequence = node.Sequence,
            Name = node.Name,
            OwnerId = node.OwnerId,
            PlannedEndDate = node.PlannedEndDate,
            ProgressWeight = node.ProgressWeight,
            EditPolicy = policy.EditPolicy,
            CanEditStructure = policy.CanEditStructure,
            IsReadOnly = policy.IsReadOnly,
            PolicyExplanation = policy.Explanation,
            PageTitle = $"Edit Node {node.Sequence}: {node.Name}"
        };
        await PopulateNodeOptionsAsync(model);
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanAdministerProjects)]
    public async Task<IActionResult> EditNode(EditProjectNodeViewModel model)
    {
        if (!ModelState.IsValid)
        {
            if (!await RefreshNodeEditorAsync(model)) return NotFound();
            if (model.IsReadOnly)
            {
                TempData["ProjectError"] = model.PolicyExplanation;
                return RedirectToAction(nameof(Details), new { id = model.ProjectId });
            }
            await PopulateNodeOptionsAsync(model);
            return this.StackView(model);
        }
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await applicationService.EditNodeAsync(model, user);
            return RedirectToAction(nameof(Details), new { id = model.ProjectId });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            ModelState.AddModelError(string.Empty, "The project or node changed concurrently. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
        }

        if (!await RefreshNodeEditorAsync(model)) return NotFound();
        if (model.IsReadOnly)
        {
            TempData["ProjectError"] = model.PolicyExplanation;
            return RedirectToAction(nameof(Details), new { id = model.ProjectId });
        }
        await PopulateNodeOptionsAsync(model);
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanAdministerProjects)]
    public async Task<IActionResult> DeleteNode(int id, int nodeId, long version)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            await applicationService.DeleteNodeAsync(id, nodeId, version, user);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (DbUpdateConcurrencyException)
        {
            TempData["ProjectError"] = "The project or node changed concurrently. Reload and try again.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["ProjectError"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<bool> RefreshNodeEditorAsync(EditProjectNodeViewModel model)
    {
        var node = await dbContext.ProjectNodes.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == model.NodeId && item.ProjectId == model.ProjectId);
        if (node == null) return false;
        var policy = await nodePolicyService.GetAsync(model.ProjectId, model.NodeId);
        model.Version = node.Version;
        model.Sequence = node.Sequence;
        model.EditPolicy = policy.EditPolicy;
        model.CanEditStructure = policy.CanEditStructure;
        model.IsReadOnly = policy.IsReadOnly;
        model.PolicyExplanation = policy.Explanation;
        model.Name = node.Name;
        model.OwnerId = node.OwnerId;
        model.PlannedEndDate = node.PlannedEndDate;
        model.ProgressWeight = node.ProgressWeight;
        foreach (var field in new[]
                 {
                     nameof(model.Version), nameof(model.Sequence), nameof(model.Name), nameof(model.OwnerId),
                     nameof(model.PlannedEndDate), nameof(model.ProgressWeight)
                 })
        {
            ModelState.Remove(field);
        }
        model.PageTitle = $"Edit Node {node.Sequence}: {node.Name}";
        return true;
    }

    private async Task PopulateNodeOptionsAsync(EditProjectNodeViewModel model)
    {
        model.Users = await userManager.Users.AsNoTracking()
            .OrderBy(user => user.DisplayName)
            .ToListAsync();
    }

    private async Task RefreshEditorStateAsync(ProjectEditorViewModel model)
    {
        if (!model.Id.HasValue) return;
        var state = await dbContext.Projects.AsNoTracking()
            .Where(project => project.Id == model.Id.Value)
            .Select(project => new { project.Status })
            .SingleOrDefaultAsync();
        if (state == null) return;
        model.Status = state.Status;
        model.CanEditInitialBudget = state.Status == ProjectStatus.Draft;
        model.CanEditStructuralFields = state.Status == ProjectStatus.Draft ||
            !await queryService.HasDownstreamBusinessDataAsync(model.Id.Value);
        model.PageTitle = state.Status == ProjectStatus.Draft ? "Edit Project Draft" : "Edit Project";
    }

    private async Task PopulateEditorOptionsAsync(ProjectEditorViewModel model)
    {
        model.Customers = await dbContext.Customers.AsNoTracking()
            .Include(customer => customer.CompanyEntity)
            .Where(customer =>
                (customer.IsActive && customer.CompanyEntity != null &&
                 customer.CompanyEntity.IsActive && customer.CompanyEntity.CanBeCustomer) ||
                (!model.IsNew && customer.Id == model.CustomerId))
            .OrderByDescending(customer => customer.IsInternal)
            .ThenBy(customer => customer.CompanyEntity!.CompanyName)
            .ToListAsync();
        model.CompanyEntities = await dbContext.CompanyEntities.AsNoTracking()
            .Where(entity => (entity.IsActive && entity.CanOwnProjects) ||
                             (!model.IsNew && entity.Id == model.OwningCompanyEntityId))
            .OrderBy(entity => entity.CompanyName)
            .ToListAsync();
        model.Users = await userManager.Users.AsNoTracking()
            .OrderBy(user => user.DisplayName)
            .ToListAsync();
        model.CurrencyOptions = await currencyService.GetOptionsAsync(model.IsNew ? null : model.Currency);
    }
}
