using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.RequirementViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class RequirementsController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    ProjectApplicationService projectApplicationService,
    ProjectQueryService projectQueryService,
    AuditService auditService,
    OutboxService outboxService,
    IStringLocalizer<RequirementsController> localizer) : Controller
{
    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Project Requirements",
        CascadedLinksIcon = "clipboard-list",
        CascadedLinksOrder = 3,
        LinkText = "Approved Projects",
        LinkOrder = 1)]
    public async Task<IActionResult> Index()
    {
        var requirements = await dbContext.Requirements
            .Include(t => t.Submitter)
            .Where(t => t.Status == RequirementStatus.Approved)
            .OrderByDescending(t => t.CreationTime)
            .ToListAsync();

        var model = new IndexViewModel
        {
            Requirements = requirements,
            PageTitle = localizer["Approved Projects"]
        };
        return this.StackView(model, "Index");
    }

    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Project Requirements",
        CascadedLinksIcon = "clipboard-list",
        CascadedLinksOrder = 3,
        LinkText = "My Requirements",
        LinkOrder = 2)]
    public async Task<IActionResult> My()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();

        var requirements = await dbContext.Requirements
            .Include(t => t.Submitter)
            .Where(t => t.SubmitterId == user.Id)
            .OrderByDescending(t => t.CreationTime)
            .ToListAsync();

        var model = new IndexViewModel
        {
            Requirements = requirements,
            PageTitle = localizer["My Requirements"]
        };
        return this.StackView(model, "Index");
    }

    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Project Requirements",
        CascadedLinksIcon = "clipboard-list",
        CascadedLinksOrder = 3,
        LinkText = "Approval History",
        LinkOrder = 3)]
    public async Task<IActionResult> History()
    {
        var requirements = await dbContext.Requirements
            .Include(t => t.Submitter)
            .OrderByDescending(t => t.UpdateTime)
            .ToListAsync();

        var model = new IndexViewModel
        {
            Requirements = requirements,
            PageTitle = localizer["Approval History"]
        };
        return this.StackView(model, "Index");
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanApproveProjectRequirements)]
    [RenderInNavBar(
        NavGroupName = "Career",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Project Requirements",
        CascadedLinksIcon = "clipboard-list",
        CascadedLinksOrder = 3,
        LinkText = "Manage Requirements",
        LinkOrder = 4)]
    public async Task<IActionResult> Manage()
    {
        var requirements = await dbContext.Requirements.AsNoTracking()
            .Where(t => t.Status == RequirementStatus.PendingApproval)
            .Include(t => t.Submitter)
            .OrderByDescending(t => t.CreationTime)
            .ToListAsync();

        var model = new IndexViewModel
        {
            Requirements = requirements,
            PageTitle = localizer["Manage Requirements"]
        };
        return this.StackView(model, "Index");
    }

    [HttpGet]
    public IActionResult Create()
    {
        return this.StackView(new EditorViewModel
        {
            PageTitle = localizer["Submit Requirement"]
        }, "Editor");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(EditorViewModel model)
    {
        if (!ModelState.IsValid)
        {
            model.PageTitle = localizer["Submit Requirement"];
            return this.StackView(model, "Editor");
        }

        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();

        var requirement = new Requirement
        {
            Title = model.Title,
            Content = model.InputMarkdown,
            SubmitterId = user.Id,
            Status = RequirementStatus.PendingApproval,
            CreationTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow
        };

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync()
            : null;
        dbContext.Requirements.Add(requirement);
        await dbContext.SaveChangesAsync();
        auditService.Append("Requirement", requirement.Id.ToString(), "Created", user, after: new
        {
            requirement.Title,
            Status = requirement.Status.ToString()
        });
        outboxService.Enqueue("RequirementCreated", new
        {
            requirement.Id,
            requirement.Title
        });
        await dbContext.SaveChangesAsync();
        if (transaction != null)
        {
            await transaction.CommitAsync();
        }

        return RedirectToAction(nameof(View), new { id = requirement.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var requirement = await dbContext.Requirements.FindAsync(id);
        if (requirement == null) return NotFound();

        var user = await userManager.GetUserAsync(User);
        var canManage = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanApproveProjectRequirements);
        var isCreator = requirement.SubmitterId == user?.Id;

        if (!canManage && !isCreator) return Unauthorized();

        if (!canManage && requirement.Status == RequirementStatus.Approved)
        {
            return BadRequest(localizer["Cannot edit a requirement that is already approved."]);
        }

        var model = new EditorViewModel
        {
            RequirementId = requirement.Id,
            Title = requirement.Title,
            InputMarkdown = requirement.Content,
            PageTitle = localizer["Edit Requirement"]
        };
        return this.StackView(model, "Editor");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(EditorViewModel model)
    {
        if (!ModelState.IsValid)
        {
            model.PageTitle = localizer["Edit Requirement"];
            return this.StackView(model, "Editor");
        }

        var requirement = await dbContext.Requirements.FindAsync(model.RequirementId);
        if (requirement == null) return NotFound();

        var user = await userManager.GetUserAsync(User);
        var canManage = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanApproveProjectRequirements);
        var isCreator = requirement.SubmitterId == user?.Id;

        if (!canManage && !isCreator) return Unauthorized();

        if (!canManage && requirement.Status == RequirementStatus.Approved)
        {
            return BadRequest(localizer["Cannot edit a requirement that is already approved."]);
        }

        if (user == null) return Unauthorized();
        var before = new
        {
            requirement.Title,
            requirement.Content,
            Status = requirement.Status.ToString()
        };
        requirement.Title = model.Title;
        requirement.Content = model.InputMarkdown;
        if (!canManage)
        {
            requirement.Status = RequirementStatus.PendingApproval;
        }
        requirement.UpdateTime = DateTime.UtcNow;
        auditService.Append("Requirement", requirement.Id.ToString(), "Updated", user, before: before, after: new
        {
            requirement.Title,
            requirement.Content,
            Status = requirement.Status.ToString()
        });
        outboxService.Enqueue("RequirementUpdated", new
        {
            requirement.Id,
            requirement.Title,
            Status = requirement.Status.ToString()
        });

        try
        {
            await dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The requirement changed concurrently. Reload and try again.");
        }

        return RedirectToAction(nameof(View), new { id = requirement.Id });
    }

    [HttpGet]
    public async Task<IActionResult> View(int id)
    {
        var requirement = await dbContext.Requirements
            .Include(t => t.Submitter)
            .Include(t => t.Project)
            .Include(t => t.Comments)
                .ThenInclude(c => c.Author)
            .Include(t => t.Comments)
                .ThenInclude(c => c.Replies)
                    .ThenInclude(r => r.Author)
            .FirstOrDefaultAsync(t => t.Id == id);

        if (requirement == null) return NotFound();

        var canCreateProjects = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanCreateProjects)).Succeeded;
        var currentUser = await userManager.GetUserAsync(User);
        var canViewAllProjects =
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded ||
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        var canAccessLinkedProject = currentUser != null && requirement.ProjectId.HasValue &&
            await projectQueryService.CanAccessAsync(requirement.ProjectId.Value, currentUser.Id, canViewAllProjects);
        var model = new ReaderViewModel
        {
            Requirement = requirement,
            LinkableProjects = canCreateProjects && currentUser != null && requirement.Status == RequirementStatus.Approved && requirement.ProjectId == null
                ? await projectQueryService.AccessibleProjects(currentUser.Id, canViewAllProjects).OrderBy(project => project.Code).ToListAsync()
                : [],
            CanAccessLinkedProject = canAccessLinkedProject,
            PageTitle = requirement.Title
        };
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Comment(int id, string content, int? replyToId)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return RedirectToAction(nameof(View), new { id });
        }

        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();

        var comment = new RequirementComment
        {
            RequirementId = id,
            AuthorId = user.Id,
            Content = content,
            ParentCommentId = replyToId,
            CreateTime = DateTime.UtcNow
        };

        dbContext.RequirementComments.Add(comment);
        auditService.Append("Requirement", id.ToString(), "CommentAdded", user, metadata: new
        {
            ReplyToCommentId = replyToId
        });
        outboxService.Enqueue("RequirementCommentAdded", new
        {
            RequirementId = id,
            AuthorId = user.Id,
            ReplyToCommentId = replyToId
        });
        await dbContext.SaveChangesAsync();

        return RedirectToAction(nameof(View), new { id });
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanCreateProjects)]
    public async Task<IActionResult> CreateProject(int id)
    {
        var requirement = await dbContext.Requirements.FindAsync(id);
        if (requirement == null) return NotFound();
        if (requirement.ProjectId.HasValue)
        {
            var user = await userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();
            var canViewAll =
                (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded ||
                (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
            if (!await projectQueryService.CanAccessAsync(requirement.ProjectId.Value, user.Id, canViewAll))
            {
                return NotFound();
            }
            return RedirectToAction("Details", "ProjectManagement", new { id = requirement.ProjectId.Value });
        }
        if (requirement.Status != RequirementStatus.Approved)
        {
            return BadRequest("Only approved requirements can create projects.");
        }

        return RedirectToAction("Create", "ProjectManagement", new { sourceRequirementId = id });
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanCreateProjects)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkProject(int id, int projectId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var requirement = await dbContext.Requirements.FindAsync(id);
        if (requirement == null) return NotFound();
        if (requirement.ProjectId.HasValue)
        {
            var canViewExistingProject =
                (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded ||
                (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
            if (!await projectQueryService.CanAccessAsync(requirement.ProjectId.Value, user.Id, canViewExistingProject))
            {
                return NotFound();
            }
            return RedirectToAction("Details", "ProjectManagement", new { id = requirement.ProjectId.Value });
        }
        if (requirement.Status != RequirementStatus.Approved)
        {
            return BadRequest("Only approved requirements can be linked to projects.");
        }
        var canViewAllProjects =
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded ||
            (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded;
        if (!await projectQueryService.CanAccessAsync(projectId, user.Id, canViewAllProjects))
        {
            return NotFound();
        }
        try
        {
            var linkedProjectId = await projectApplicationService.LinkApprovedRequirementAsync(id, projectId, user);
            return RedirectToAction("Details", "ProjectManagement", new { id = linkedProjectId });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The requirement changed while it was being linked. Reload and try again.");
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanApproveProjectRequirements)]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Approve(int id) =>
        ChangeRequirementStatusAsync(id, RequirementStatus.Approved);

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanApproveProjectRequirements)]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Reject(int id) =>
        ChangeRequirementStatusAsync(id, RequirementStatus.Rejected);

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanApproveProjectRequirements)]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> RequestChanges(int id) =>
        ChangeRequirementStatusAsync(id, RequirementStatus.RequestChanges);

    private async Task<IActionResult> ChangeRequirementStatusAsync(int id, RequirementStatus nextStatus)
    {
        var requirement = await dbContext.Requirements.FindAsync(id);
        if (requirement == null) return NotFound();
        if (requirement.Status != RequirementStatus.PendingApproval)
        {
            return Conflict("Only pending requirements can be approved, rejected, or returned for changes.");
        }
        if (requirement.ProjectId.HasValue && nextStatus != RequirementStatus.Approved)
        {
            return Conflict("A requirement linked to a project cannot be rejected or returned for changes.");
        }

        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var previous = requirement.Status;
        requirement.Status = nextStatus;
        requirement.UpdateTime = DateTime.UtcNow;
        auditService.Append("Requirement", requirement.Id.ToString(), "StatusChanged", user,
            before: new { Status = previous.ToString() },
            after: new { Status = requirement.Status.ToString() });
        outboxService.Enqueue("RequirementStatusChanged", new
        {
            requirement.Id,
            From = previous.ToString(),
            To = requirement.Status.ToString()
        });
        try
        {
            await dbContext.SaveChangesAsync();
            return RedirectToAction(nameof(Manage));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The requirement status changed concurrently. Reload and try again.");
        }
    }
}
