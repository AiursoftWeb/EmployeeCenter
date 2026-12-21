using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Agent;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/ai")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanChatWithAi)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AiAssistantApiController(
    EmployeeCenterAgentService agentService,
    EmployeeCenterConversationService conversationService,
    UserManager<User> userManager) : ControllerBase
{
    [HttpPost("ask")]
    public async Task<IActionResult> Ask([FromBody] AskAiRequest request, CancellationToken cancellationToken)
    {
        var actor = await agentService.BuildActorAsync(User, cancellationToken);
        if (actor is null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var language = string.IsNullOrWhiteSpace(request.Language)
            ? CultureInfo.CurrentUICulture.NativeName
            : request.Language.Trim();
        var history = (request.History ?? [])
            .Where(h => h is not null)
            .Select(h => new EmployeeAgentHistoryEntry(h!.Role, h.Content))
            .ToArray();

        var admission = await conversationService.StartLegacyTaskAsync(
            actor,
            request.Question,
            history,
            language,
            cancellationToken);

        if (admission.Error is not null)
        {
            if (admission.Error == "InvalidMessage")
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.InvalidInput,
                    Message = "Question must contain 1 to 4000 characters."
                });
            }

            if (admission.Error == "InvalidHistory")
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.InvalidInput,
                    Message = $"History may contain at most {EmployeeCenterAgentService.MaxLegacyHistoryEntries} entries and {EmployeeCenterAgentService.MaxLegacyHistoryCharacters} total characters."
                });
            }

            var message = admission.Error == "RateLimited"
                ? "Too many AI requests. You can ask up to 20 questions every 15 minutes."
                : "The AI assistant is busy or you already have a question in progress.";

            return this.Protocol(new AiurResponse
            {
                Code = Code.TooManyRequests,
                Message = message
            });
        }

        return this.Protocol(new AskAiResponse
        {
            Code = Code.JobDone,
            Message = "AI task queued.",
            TaskId = admission.TaskId!,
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

        var state = conversationService.GetLegacyTask(userId, taskId);
        if (state is null)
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
