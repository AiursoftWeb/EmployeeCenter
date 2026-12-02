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

[Route("api/v1/onboarding")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class OnboardingApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager,
    IAuthorizationService authorizationService) : ControllerBase
{
    [HttpGet("mine")]
    public async Task<IActionResult> Mine()
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var tasks = await context.OnboardingTasks
            .AsNoTracking()
            .OrderBy(t => t.Order)
            .ThenBy(t => t.Id)
            .ToListAsync();

        var logs = await context.OnboardingTaskLogs
            .AsNoTracking()
            .Where(l => l.UserId == userId)
            .OrderByDescending(l => l.StartTime)
            .ToListAsync();

        var now = DateTime.UtcNow;
        var items = tasks.Select(t =>
        {
            var taskLogs = logs.Where(l => l.TaskId == t.Id).ToList();
            var completedLog = taskLogs.FirstOrDefault(l => l.CompletionTime.HasValue);
            var activeLog = taskLogs.FirstOrDefault(l => !l.CompletionTime.HasValue);

            var status = completedLog != null
                ? "Completed"
                : activeLog != null
                    ? "InProgress"
                    : "NotStarted";
            var refLog = completedLog ?? activeLog;

            return new MyOnboardingTaskDto
            {
                Id = t.Id,
                Order = t.Order,
                ExpectedDurationSeconds = t.ExpectedDurationSeconds,
                Title = t.Title,
                Description = t.Description,
                StartLink = t.StartLink,
                Status = status,
                StartTime = refLog?.StartTime,
                CompletionTime = completedLog?.CompletionTime,
                CanCompleteNow = completedLog == null && activeLog != null && now >= activeLog.StartTime.AddSeconds(30)
            };
        }).ToList();

        return this.Protocol(new MyOnboardingResponse
        {
            Code = Code.ResultShown,
            Message = "My onboarding tasks retrieved.",
            CompletedCount = items.Count(i => string.Equals(i.Status, "Completed", StringComparison.Ordinal)),
            TotalCount = items.Count,
            Tasks = items
        });
    }

    [HttpPost("start/{taskId:int}")]
    public async Task<IActionResult> Start(int taskId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var task = await context.OnboardingTasks.FindAsync(taskId);
        if (task == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Onboarding task #{taskId} not found." });
        }

        var log = await context.OnboardingTaskLogs
            .FirstOrDefaultAsync(l => l.UserId == userId && l.TaskId == taskId && l.CompletionTime == null);

        if (log == null)
        {
            log = new OnboardingTaskLog
            {
                UserId = userId,
                TaskId = taskId,
                StartTime = DateTime.UtcNow
            };
            context.OnboardingTaskLogs.Add(log);
            await context.SaveChangesAsync();
        }

        return this.Protocol(new OnboardingTaskActionResponse
        {
            Code = Code.JobDone,
            Message = "Onboarding task started.",
            TaskId = task.Id,
            StartLink = task.StartLink,
            StartTime = log.StartTime,
            CompletionTime = log.CompletionTime
        });
    }

    [HttpPost("complete/{taskId:int}")]
    public async Task<IActionResult> Complete(int taskId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var task = await context.OnboardingTasks.FindAsync(taskId);
        if (task == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Onboarding task #{taskId} not found." });
        }

        var log = await context.OnboardingTaskLogs
            .FirstOrDefaultAsync(l => l.UserId == userId && l.TaskId == taskId && l.CompletionTime == null);
        if (log == null)
        {
            return this.InvalidInput("Task not started or already completed.");
        }

        if (DateTime.UtcNow < log.StartTime.AddSeconds(30))
        {
            return this.InvalidInput("You must wait at least 30 seconds after starting the task before completing it.");
        }

        log.CompletionTime = DateTime.UtcNow;
        await context.SaveChangesAsync();

        return this.Protocol(new OnboardingTaskActionResponse
        {
            Code = Code.JobDone,
            Message = "Onboarding task completed.",
            TaskId = task.Id,
            StartLink = task.StartLink,
            StartTime = log.StartTime,
            CompletionTime = log.CompletionTime
        });
    }

    [HttpGet("tasks")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageOnboarding)]
    public async Task<IActionResult> ListTasks()
    {
        var tasks = await context.OnboardingTasks
            .AsNoTracking()
            .OrderBy(t => t.Order)
            .ThenBy(t => t.Id)
            .ToListAsync();

        var canReadUsers = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanReadUsers)).Succeeded;
        List<EmployeeOnboardingProgressDto> progresses = [];
        if (canReadUsers)
        {
            var users = await context.Users
                .AsNoTracking()
                .Include(u => u.OnboardingTaskLogs)
                .ToListAsync();

            progresses = users.Select(u =>
            {
                var completed = u.OnboardingTaskLogs
                    .Where(l => l.CompletionTime != null)
                    .Select(l => l.TaskId)
                    .Distinct()
                    .Count();
                var pct = tasks.Count == 0 ? 0.0 : Math.Round((double)completed / tasks.Count * 100.0, 2);
                return new EmployeeOnboardingProgressDto
                {
                    UserId = u.Id,
                    DisplayName = u.DisplayName,
                    Email = u.Email,
                    CompletedTasksCount = completed,
                    TotalTasksCount = tasks.Count,
                    ProgressPercentage = pct
                };
            })
            .OrderByDescending(p => p.ProgressPercentage)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        }

        return this.Protocol(new OnboardingAdminListResponse
        {
            Code = Code.ResultShown,
            Message = "Onboarding tasks retrieved.",
            Tasks = tasks.Select(MapTask).ToList(),
            IncludesEmployeeProgress = canReadUsers,
            EmployeeProgresses = progresses
        });
    }

    [HttpPost("tasks")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageOnboarding)]
    public async Task<IActionResult> CreateTask([FromBody] SaveOnboardingTaskRequest request)
    {
        if (!IsValidStartLink(request.StartLink))
        {
            return this.InvalidInput("StartLink must be a valid HTTP/HTTPS URL or relative path.");
        }

        var task = new OnboardingTask
        {
            Order = request.Order,
            ExpectedDurationSeconds = Math.Max(0, request.ExpectedDurationSeconds),
            Title = request.Title.Trim(),
            Description = request.Description.Trim(),
            StartLink = request.StartLink.Trim()
        };

        context.OnboardingTasks.Add(task);
        await context.SaveChangesAsync();

        return this.Protocol(new OnboardingTaskDetailResponse
        {
            Code = Code.JobDone,
            Message = "Onboarding task created.",
            Task = MapTask(task)
        });
    }

    [HttpPut("tasks/{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageOnboarding)]
    public async Task<IActionResult> UpdateTask(int id, [FromBody] SaveOnboardingTaskRequest request)
    {
        var task = await context.OnboardingTasks.FindAsync(id);
        if (task == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Onboarding task #{id} not found." });
        }

        if (!IsValidStartLink(request.StartLink))
        {
            return this.InvalidInput("StartLink must be a valid HTTP/HTTPS URL or relative path.");
        }

        task.Order = request.Order;
        task.ExpectedDurationSeconds = Math.Max(0, request.ExpectedDurationSeconds);
        task.Title = request.Title.Trim();
        task.Description = request.Description.Trim();
        task.StartLink = request.StartLink.Trim();

        await context.SaveChangesAsync();

        return this.Protocol(new OnboardingTaskDetailResponse
        {
            Code = Code.JobDone,
            Message = "Onboarding task updated.",
            Task = MapTask(task)
        });
    }

    [HttpDelete("tasks/{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageOnboarding)]
    public async Task<IActionResult> DeleteTask(int id)
    {
        var task = await context.OnboardingTasks.FindAsync(id);
        if (task == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Onboarding task #{id} not found." });
        }

        context.OnboardingTasks.Remove(task);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Onboarding task deleted." });
    }

    private static bool IsValidStartLink(string link)
    {
        var trimmed = link.Trim();
        if (trimmed.StartsWith('/')) return true;
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static OnboardingTaskDto MapTask(OnboardingTask task) => new()
    {
        Id = task.Id,
        Order = task.Order,
        ExpectedDurationSeconds = task.ExpectedDurationSeconds,
        Title = task.Title,
        Description = task.Description,
        StartLink = task.StartLink
    };
}
