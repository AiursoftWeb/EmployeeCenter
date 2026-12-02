using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/requirements")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class RequirementsApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager,
    IAuthorizationService authorizationService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string scope = "approved")
    {
        var normalized = scope.Trim().ToLowerInvariant();
        IQueryable<Requirement> query = context.Requirements
            .AsNoTracking()
            .Include(r => r.Submitter);

        switch (normalized)
        {
            case "approved":
                query = query.Where(r => r.Status == RequirementStatus.Approved)
                    .OrderByDescending(r => r.CreationTime);
                break;
            case "mine":
            {
                var userId = userManager.GetUserId(User);
                if (string.IsNullOrEmpty(userId))
                {
                    return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
                }
                query = query.Where(r => r.SubmitterId == userId)
                    .OrderByDescending(r => r.CreationTime);
                break;
            }
            case "history":
            case "all":
                query = query.OrderByDescending(r => r.UpdateTime);
                break;
            case "pending":
            {
                var canApprove = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveProjectRequirements)).Succeeded;
                if (!canApprove)
                {
                    return this.Protocol(new AiurResponse
                    {
                        Code = Code.Unauthorized,
                        Message = $"Viewing pending requirements requires '{AppPermissionNames.CanApproveProjectRequirements}'."
                    });
                }
                query = query.Where(r => r.Status == RequirementStatus.PendingApproval)
                    .OrderByDescending(r => r.CreationTime);
                break;
            }
            default:
                return this.InvalidInput($"Invalid scope '{scope}'. Valid scopes: approved, mine, history, pending.");
        }

        var items = await query.ToListAsync();
        return this.Protocol(new RequirementListResponse
        {
            Code = Code.ResultShown,
            Message = "Requirements retrieved.",
            Requirements = items.Select(MapSummary).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var requirement = await LoadRequirementAsync(id);
        if (requirement == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Requirement #{id} not found." });
        }

        return this.Protocol(new RequirementDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Requirement retrieved.",
            Requirement = MapDetail(requirement)
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveRequirementRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var requirement = new Requirement
        {
            Title = request.Title.Trim(),
            Content = request.Content,
            SubmitterId = user.Id,
            Status = RequirementStatus.PendingApproval,
            CreationTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow
        };

        context.Requirements.Add(requirement);
        await context.SaveChangesAsync();

        var loaded = await LoadRequirementAsync(requirement.Id);
        return this.Protocol(new RequirementDetailResponse
        {
            Code = Code.JobDone,
            Message = "Requirement submitted.",
            Requirement = MapDetail(loaded!)
        });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] SaveRequirementRequest request)
    {
        var requirement = await context.Requirements.FindAsync(id);
        if (requirement == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Requirement #{id} not found." });
        }

        var userId = userManager.GetUserId(User);
        var canApprove = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveProjectRequirements)).Succeeded;
        var isCreator = string.Equals(requirement.SubmitterId, userId, StringComparison.Ordinal);

        if (!canApprove && !isCreator)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "Only the submitter or a requirement approver can edit this requirement."
            });
        }

        if (!canApprove && requirement.Status == RequirementStatus.Approved)
        {
            return this.InvalidInput("Cannot edit a requirement that is already approved.");
        }

        requirement.Title = request.Title.Trim();
        requirement.Content = request.Content;
        if (!canApprove)
        {
            requirement.Status = RequirementStatus.PendingApproval;
        }
        requirement.UpdateTime = DateTime.UtcNow;

        await context.SaveChangesAsync();

        var loaded = await LoadRequirementAsync(requirement.Id);
        return this.Protocol(new RequirementDetailResponse
        {
            Code = Code.JobDone,
            Message = "Requirement updated.",
            Requirement = MapDetail(loaded!)
        });
    }

    [HttpPost("{id:int}/approve")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanApproveProjectRequirements)]
    public Task<IActionResult> Approve(int id) => UpdateStatusAsync(id, RequirementStatus.Approved, "Requirement approved.");

    [HttpPost("{id:int}/reject")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanApproveProjectRequirements)]
    public Task<IActionResult> Reject(int id) => UpdateStatusAsync(id, RequirementStatus.Rejected, "Requirement rejected.");

    [HttpPost("{id:int}/request-changes")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanApproveProjectRequirements)]
    public Task<IActionResult> RequestChanges(int id) => UpdateStatusAsync(id, RequirementStatus.RequestChanges, "Requirement marked as request changes.");

    [HttpPost("{id:int}/comments")]
    public async Task<IActionResult> AddComment(int id, [FromBody] AddRequirementCommentRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        if (!await context.Requirements.AnyAsync(r => r.Id == id))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Requirement #{id} not found." });
        }

        if (request.ReplyToId.HasValue)
        {
            var parentExists = await context.RequirementComments
                .AnyAsync(c => c.Id == request.ReplyToId.Value && c.RequirementId == id);
            if (!parentExists)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"Parent comment #{request.ReplyToId.Value} not found on requirement #{id}."
                });
            }
        }

        var comment = new RequirementComment
        {
            RequirementId = id,
            AuthorId = user.Id,
            Content = request.Content.Trim(),
            ParentCommentId = request.ReplyToId,
            CreateTime = DateTime.UtcNow
        };

        context.RequirementComments.Add(comment);
        await context.SaveChangesAsync();

        return this.Protocol(new RequirementCommentResponse
        {
            Code = Code.JobDone,
            Message = "Comment added.",
            Comment = new RequirementCommentDto
            {
                Id = comment.Id,
                RequirementId = comment.RequirementId,
                ParentCommentId = comment.ParentCommentId,
                AuthorId = comment.AuthorId,
                AuthorDisplayName = user.DisplayName,
                Content = comment.Content,
                CreateTime = comment.CreateTime,
                Replies = []
            }
        });
    }

    private async Task<IActionResult> UpdateStatusAsync(int id, RequirementStatus status, string message)
    {
        var requirement = await context.Requirements.FindAsync(id);
        if (requirement == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Requirement #{id} not found." });
        }

        requirement.Status = status;
        requirement.UpdateTime = DateTime.UtcNow;
        await context.SaveChangesAsync();

        var loaded = await LoadRequirementAsync(requirement.Id);
        return this.Protocol(new RequirementDetailResponse
        {
            Code = Code.JobDone,
            Message = message,
            Requirement = MapDetail(loaded!)
        });
    }

    private Task<Requirement?> LoadRequirementAsync(int id) =>
        context.Requirements
            .AsNoTracking()
            .Include(r => r.Submitter)
            .Include(r => r.Comments)
                .ThenInclude(c => c.Author)
            .FirstOrDefaultAsync(r => r.Id == id);

    private static RequirementSummaryDto MapSummary(Requirement r) => new()
    {
        Id = r.Id,
        Title = r.Title,
        Status = r.Status.ToString(),
        SubmitterId = r.SubmitterId,
        SubmitterDisplayName = r.Submitter?.DisplayName,
        CreationTime = r.CreationTime,
        UpdateTime = r.UpdateTime
    };

    private static RequirementDetailDto MapDetail(Requirement r)
    {
        var allComments = r.Comments
            .OrderBy(c => c.CreateTime)
            .ToList();

        var dtoMap = allComments.ToDictionary(
            c => c.Id,
            c => new RequirementCommentDto
            {
                Id = c.Id,
                RequirementId = c.RequirementId,
                ParentCommentId = c.ParentCommentId,
                AuthorId = c.AuthorId,
                AuthorDisplayName = c.Author?.DisplayName,
                Content = c.Content,
                CreateTime = c.CreateTime,
                Replies = []
            });

        List<RequirementCommentDto> roots = [];
        foreach (var comment in allComments)
        {
            var dto = dtoMap[comment.Id];
            if (comment.ParentCommentId.HasValue && dtoMap.TryGetValue(comment.ParentCommentId.Value, out var parent))
            {
                parent.Replies.Add(dto);
            }
            else
            {
                roots.Add(dto);
            }
        }

        return new RequirementDetailDto
        {
            Id = r.Id,
            Title = r.Title,
            Content = r.Content,
            Status = r.Status.ToString(),
            SubmitterId = r.SubmitterId,
            SubmitterDisplayName = r.Submitter?.DisplayName,
            CreationTime = r.CreationTime,
            UpdateTime = r.UpdateTime,
            Comments = roots
        };
    }
}
