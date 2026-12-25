using System.Globalization;
using System.Security.Claims;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Agent;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanChatWithAi)]
public class AiAssistantController(
    EmployeeCenterAgentService agentService,
    EmployeeCenterConversationService conversationService,
    IStringLocalizer<AiAssistantController> localizer) : Controller
{
    public sealed record SendMessageRequest(
        string Message,
        Guid? ConversationId = null,
        string? CurrentPath = null);

    [HttpPost]
    [ValidateAntiForgeryToken]
    [LimitPerMin(60)]
    public async Task<IActionResult> SendMessage(
        [FromBody] SendMessageRequest? input,
        CancellationToken cancellationToken)
    {
        if (input is null || string.IsNullOrWhiteSpace(input.Message) || input.Message.Length > 4000)
        {
            return ConversationJson(
                new { ErrorMessage = localizer["Please enter a question of at most 4000 characters."].Value },
                StatusCodes.Status400BadRequest);
        }

        if (!await agentService.IsConfiguredAsync())
        {
            return ConversationJson(
                new { ErrorMessage = localizer["The AI assistant is not configured."].Value },
                StatusCodes.Status400BadRequest);
        }

        var actor = await agentService.BuildActorAsync(User, cancellationToken);
        if (actor is null)
        {
            return Challenge();
        }

        var admission = await conversationService.SendAsync(
            actor,
            input.Message,
            input.ConversationId,
            CultureInfo.CurrentUICulture.NativeName,
            input.CurrentPath,
            cancellationToken);

        if (admission.Error == "NotFound")
        {
            return NotFound();
        }

        if (admission.Error is not null)
        {
            int? retryAfterSeconds = null;
            if (admission.RetryAfter is { } retryAfter)
            {
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                Response.Headers.RetryAfter = retryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
            }

            var isRateOrBusy = admission.Error is "Busy" or "RateLimited";
            var errorMessage = admission.Error switch
            {
                "RateLimited" => string.Format(
                    localizer["You can ask up to 20 questions every 15 minutes. Try again in {0} min."].Value,
                    FormatRetryMinutes(admission.RetryAfter)),
                "Busy" => localizer["The assistant is busy or you already have a question in progress. Please try again shortly."].Value,
                "Capacity" => localizer["This conversation reached its limit. Start a new conversation to continue."].Value,
                _ => localizer["The request could not be started. Wait a moment or start a new conversation."].Value
            };

            return ConversationJson(
                new
                {
                    ErrorMessage = errorMessage,
                    Code = admission.Error,
                    RetryAfterSeconds = retryAfterSeconds
                },
                isRateOrBusy ? StatusCodes.Status429TooManyRequests : StatusCodes.Status400BadRequest);
        }

        return ConversationJson(new { admission.ConversationId });
    }

    [HttpGet]
    [LimitPerMin(60)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Conversations()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        return ConversationJson(new { Conversations = conversationService.ListConversations(userId) });
    }

    [HttpGet]
    [LimitPerMin(240)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Status(Guid conversationId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var snapshot = conversationService.GetStatus(userId, conversationId);
        if (snapshot is null)
        {
            return NotFound();
        }

        return ConversationJson(LocalizeSnapshot(snapshot));
    }

    [HttpGet]
    [LimitPerMin(120)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task Stream(Guid conversationId, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var subscription = conversationService.Subscribe(userId, conversationId);
        if (subscription is null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var lease = subscription.Lease;
        Response.Headers.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers["X-Accel-Buffering"] = "no";

        var lastSentVersion = subscription.InitialSnapshot.Version;
        await WriteSseEventAsync("snapshot", LocalizeSnapshot(subscription.InitialSnapshot), cancellationToken);
        if (subscription.InitialSnapshot.State is not ("Thinking" or "Working"))
        {
            return;
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var keepaliveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                keepaliveCts.CancelAfter(TimeSpan.FromSeconds(15));
                bool hasNext;
                try
                {
                    hasNext = await subscription.Reader.WaitToReadAsync(keepaliveCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    await Response.WriteAsync(": keepalive\n\n", cancellationToken);
                    await Response.Body.FlushAsync(cancellationToken);
                    continue;
                }

                if (!hasNext)
                {
                    var finalSnapshot = conversationService.GetStatus(userId, conversationId);
                    if (finalSnapshot is not null && finalSnapshot.Version != lastSentVersion)
                    {
                        await WriteSseEventAsync("snapshot", LocalizeSnapshot(finalSnapshot), cancellationToken);
                    }

                    break;
                }

                while (subscription.Reader.TryRead(out var ev))
                {
                    if (ev.Kind == "delta")
                    {
                        await WriteSseEventAsync("delta", new { ev.Text, ev.Reset }, cancellationToken);
                    }
                    else
                    {
                        var snapshot = conversationService.GetStatus(userId, conversationId);
                        if (snapshot is null) return;
                        if (snapshot.Version != lastSentVersion)
                        {
                            lastSentVersion = snapshot.Version;
                            await WriteSseEventAsync("snapshot", LocalizeSnapshot(snapshot), cancellationToken);
                        }

                        if (snapshot.State is not ("Thinking" or "Working"))
                        {
                            return;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client disconnected.
        }
    }

    private AgentConversationSnapshot LocalizeSnapshot(AgentConversationSnapshot snapshot) =>
        snapshot with
        {
            ErrorMessage = snapshot.ErrorMessage switch
            {
                "MaxIterations" => localizer["The assistant reached its step limit before completing this answer. Send a follow-up message to continue."].Value,
                null => null,
                _ => localizer["The assistant could not complete this turn. Please try again or start a new conversation."].Value
            }
        };

    private async Task WriteSseEventAsync(string eventName, object payload, CancellationToken cancellationToken)
    {
        var json = JsonConvert.SerializeObject(payload, new JsonSerializerSettings
        {
            ContractResolver = new DefaultContractResolver()
        });
        await Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [LimitPerMin(60)]
    public IActionResult Cancel(Guid conversationId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        return conversationService.Cancel(userId, conversationId)
            ? ConversationJson(new { Success = true })
            : NotFound();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [LimitPerMin(60)]
    public IActionResult Delete(Guid conversationId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        return ConversationJson(new { Deleted = conversationService.Delete(userId, conversationId) });
    }

    // Legacy single-shot async endpoint preserved for backwards compatibility, backed by the same RBAC AgentService
    // and per-user rate limiter (20 requests per 15 minutes).
    [HttpPost]
    public async Task<IActionResult> Ask([FromBody] AskRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 4000)
        {
            return CamelCaseJson(
                new { error = localizer["Please enter a question of at most 4000 characters."].Value },
                StatusCodes.Status400BadRequest);
        }

        var actor = await agentService.BuildActorAsync(User, cancellationToken);
        if (actor is null)
        {
            return Challenge();
        }

        var history = (request.History ?? [])
            .Where(h => h is not null)
            .Select(h => new EmployeeAgentHistoryEntry(h!.Role, h.Content))
            .ToArray();

        var admission = await conversationService.StartLegacyTaskAsync(
            actor,
            request.Question,
            history,
            CultureInfo.CurrentUICulture.NativeName,
            cancellationToken);

        if (admission.Error is not null)
        {
            if (admission.Error is "InvalidMessage" or "InvalidHistory")
            {
                var validationMessage = admission.Error == "InvalidHistory"
                    ? localizer["Conversation history exceeds the allowed limit."].Value
                    : localizer["Please enter a question of at most 4000 characters."].Value;
                return CamelCaseJson(new { error = validationMessage }, StatusCodes.Status400BadRequest);
            }

            if (admission.RetryAfter is { } retryAfter)
            {
                Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                    .ToString(CultureInfo.InvariantCulture);
            }

            var message = admission.Error == "RateLimited"
                ? string.Format(
                    localizer["You can ask up to 20 questions every 15 minutes. Try again in {0} min."].Value,
                    FormatRetryMinutes(admission.RetryAfter))
                : localizer["The assistant is busy or you already have a question in progress. Please try again shortly."].Value;

            return CamelCaseJson(new { error = message }, StatusCodes.Status429TooManyRequests);
        }

        return CamelCaseJson(new { taskId = admission.TaskId });
    }

    [HttpGet]
    public IActionResult CheckStatus(string taskId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var task = conversationService.GetLegacyTask(userId, taskId);
        if (task is null)
        {
            return NotFound();
        }

        return CamelCaseJson(new TaskStatus
        {
            TaskId = task.TaskId,
            Status = task.Status,
            Answer = task.Answer,
            ErrorMessage = task.ErrorMessage
        });
    }

    private static int FormatRetryMinutes(TimeSpan? retryAfter) =>
        Math.Max(1, (int)Math.Ceiling((retryAfter ?? TimeSpan.FromMinutes(1)).TotalMinutes));

    private static JsonResult ConversationJson(object value, int statusCode = StatusCodes.Status200OK) => new(
        value,
        new JsonSerializerSettings
        {
            ContractResolver = new DefaultContractResolver()
        })
    {
        StatusCode = statusCode
    };

    private static JsonResult CamelCaseJson(object value, int statusCode = StatusCodes.Status200OK) => new(
        value,
        new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        })
    {
        StatusCode = statusCode
    };
}

public class TaskStatus
{
    [JsonProperty("taskId")]
    public required string TaskId { get; set; }

    [JsonProperty("status")]
    public required string Status { get; set; } // Processing, Completed, Error

    [JsonProperty("answer")]
    public string? Answer { get; set; }

    [JsonProperty("errorMessage")]
    public string? ErrorMessage { get; set; }
}

public class ChatMessage
{
    [JsonProperty("role")]
    public required string Role { get; set; } // "user" or "assistant"

    [JsonProperty("content")]
    public required string Content { get; set; }
}

public class AskRequest
{
    [JsonProperty("question")]
    public required string Question { get; set; }

    [JsonProperty("history")]
    public ChatMessage?[]? History { get; set; } = [];
}
