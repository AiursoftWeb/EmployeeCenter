using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Canon.ScheduledTasks;
using Aiursoft.Canon.TaskQueue;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/jobs")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanViewBackgroundJobs)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class JobsApiController(
    ServiceTaskQueue taskQueue,
    BackgroundJobRegistry jobRegistry,
    IEnumerable<ScheduledTaskRegistration> scheduledTasks) : ControllerBase
{
    [HttpGet]
    public IActionResult List()
    {
        var oneHourAgo = TimeSpan.FromHours(1);
        var pending = taskQueue.GetPendingTasks();
        var processing = taskQueue.GetProcessingTasks();
        var recentCompleted = taskQueue.GetRecentCompletedTasks(oneHourAgo);

        var recentRuns = pending
            .Concat(processing)
            .Concat(recentCompleted)
            .OrderByDescending(t => t.QueuedAt)
            .Select(t => new BackgroundJobRunDto
            {
                JobId = t.TaskId,
                JobName = t.TaskName,
                QueueName = t.QueueName,
                ServiceTypeName = t.ServiceType.Name,
                Status = t.Status.ToString(),
                QueuedAt = t.QueuedAt,
                StartedAt = t.StartedAt,
                CompletedAt = t.CompletedAt,
                ErrorMessage = t.ErrorMessage
            })
            .ToList();

        var scheduledByType = scheduledTasks
            .GroupBy(t => t.JobType)
            .ToDictionary(g => g.Key, g => g.First());

        var lastRunAtByType = taskQueue.GetAllTasks()
            .Select(t => new { t.ServiceType, LastRunAt = t.CompletedAt ?? t.StartedAt })
            .Where(x => x.LastRunAt.HasValue)
            .GroupBy(x => x.ServiceType)
            .ToDictionary(g => g.Key, g => g.Max(x => x.LastRunAt!.Value));

        var registeredJobs = jobRegistry.GetAll()
            .Select(job =>
            {
                scheduledByType.TryGetValue(job.JobType, out var schedule);
                var hasLastRun = lastRunAtByType.TryGetValue(job.JobType, out var lastRunAt);
                return new RegisteredJobDto
                {
                    JobTypeName = job.JobType.Name,
                    Name = job.Name ?? job.JobType.Name,
                    Description = job.Description ?? string.Empty,
                    PeriodSeconds = schedule?.Period.TotalSeconds,
                    StartDelaySeconds = schedule?.StartDelay.TotalSeconds,
                    LastRunAt = hasLastRun ? lastRunAt : null
                };
            })
            .OrderBy(j => j.JobTypeName, StringComparer.Ordinal)
            .ToList();

        return this.Protocol(new BackgroundJobsResponse
        {
            Code = Code.ResultShown,
            Message = "Background jobs retrieved.",
            RegisteredJobs = registeredJobs,
            RecentRuns = recentRuns
        });
    }

    [HttpPost("trigger")]
    public IActionResult Trigger([FromBody] TriggerJobRequest request)
    {
        var requestedName = request.JobTypeName.Trim();
        var match = jobRegistry.GetAll().FirstOrDefault(j =>
            string.Equals(j.JobType.Name, requestedName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(j.JobType.FullName, requestedName, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Registered background job '{requestedName}' not found."
            });
        }

        jobRegistry.TriggerNow(match.JobType.Name);
        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Background job '{match.JobType.Name}' triggered."
        });
    }

    [HttpPost("{jobId:guid}/cancel")]
    public IActionResult Cancel(Guid jobId)
    {
        taskQueue.CancelTask(jobId);
        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Cancellation requested for background job '{jobId}'."
        });
    }
}
