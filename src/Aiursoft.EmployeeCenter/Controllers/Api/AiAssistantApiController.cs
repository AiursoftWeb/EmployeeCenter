using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/ai")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanChatWithAi)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AiAssistantApiController(
    IOptions<AppSettings> appSettings,
    IHttpClientFactory httpClientFactory,
    IServiceScopeFactory scopeFactory,
    IMemoryCache cache,
    UserManager<User> userManager) : ControllerBase
{
    private sealed class CachedAiTask
    {
        public required string TaskId { get; init; }
        public required string OwnerUserId { get; init; }
        public required string Status { get; set; }
        public string? Answer { get; set; }
        public string? ErrorMessage { get; set; }
    }

    private sealed class AgentHttpResponse
    {
        [JsonPropertyName("answer")]
        public string? Answer { get; set; }
    }

    [HttpPost("ask")]
    public IActionResult Ask([FromBody] AskAiRequest request)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var rateLimitKey = $"ai-api-rate-limit-{userId}";
        if (!cache.TryGetValue(rateLimitKey, out int count))
        {
            count = 0;
        }

        if (count >= 5)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.TooManyRequests,
                Message = "Too many AI requests. Please try again in a minute."
            });
        }

        cache.Set(rateLimitKey, count + 1, TimeSpan.FromMinutes(1));

        var taskId = Guid.NewGuid().ToString("N");
        var state = new CachedAiTask
        {
            TaskId = taskId,
            OwnerUserId = userId,
            Status = "Processing"
        };
        cache.Set($"ai-api-task-{taskId}", state, TimeSpan.FromMinutes(30));

        var language = string.IsNullOrWhiteSpace(request.Language)
            ? CultureInfo.CurrentUICulture.NativeName
            : request.Language.Trim();
        var question = request.Question;
        var history = request.History.ToList();

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
                var systemPrompt = await settingsService.GetSettingValueAsync(SettingsMap.AiAssistantSystemPrompt);
                systemPrompt = systemPrompt.Replace("{{LANG}}", language);

                var fullQuestion = new StringBuilder();
                if (history.Count > 0)
                {
                    fullQuestion.AppendLine("Previous conversation history:");
                    foreach (var msg in history)
                    {
                        var speaker = string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase)
                            ? "User"
                            : "Assistant";
                        fullQuestion.AppendLine($"{speaker}: {msg.Content}");
                    }
                    fullQuestion.AppendLine();
                    fullQuestion.AppendLine("Current Question:");
                }
                fullQuestion.Append(question);

                var client = httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromMinutes(10);
                var response = await client.PostAsJsonAsync(appSettings.Value.Agent.Endpoint, new
                {
                    system_prompt = systemPrompt,
                    question = fullQuestion.ToString()
                });

                if (!response.IsSuccessStatusCode)
                {
                    state.Status = "Error";
                    state.ErrorMessage = $"Agent responded with HTTP {(int)response.StatusCode}.";
                    cache.Set($"ai-api-task-{taskId}", state, TimeSpan.FromMinutes(30));
                    return;
                }

                var result = await response.Content.ReadFromJsonAsync<AgentHttpResponse>();
                state.Answer = result?.Answer ?? "No answer received.";
                state.Status = "Completed";
                cache.Set($"ai-api-task-{taskId}", state, TimeSpan.FromMinutes(30));
            }
            catch (Exception ex)
            {
                state.Status = "Error";
                state.ErrorMessage = $"Agent failed to respond: {ex.Message}";
                cache.Set($"ai-api-task-{taskId}", state, TimeSpan.FromMinutes(30));
            }
        });

        return this.Protocol(new AskAiResponse
        {
            Code = Code.JobDone,
            Message = "AI task queued.",
            TaskId = taskId,
            Status = "Processing"
        });
    }

    [HttpGet("tasks/{taskId}")]
    public IActionResult GetTask(string taskId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        if (!cache.TryGetValue($"ai-api-task-{taskId.Trim()}", out CachedAiTask? state) ||
            state == null ||
            !string.Equals(state.OwnerUserId, userId, StringComparison.Ordinal))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"AI task '{taskId}' not found." });
        }

        return this.Protocol(new AiTaskStatusResponse
        {
            Code = Code.ResultShown,
            Message = "AI task status retrieved.",
            TaskId = state.TaskId,
            Status = state.Status,
            Answer = state.Answer,
            ErrorMessage = state.ErrorMessage
        });
    }
}
