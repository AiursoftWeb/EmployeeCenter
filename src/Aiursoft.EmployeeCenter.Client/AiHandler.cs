using System.CommandLine;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class AiHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "ai";
    protected override string Description => "Consult the company AI assistant.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new AskHandler(env),
        new StatusHandler(env)
    ];

    private sealed class AskHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "ask";
        protected override string Description => "Submit a question to the AI assistant (requires CanChatWithAi).";

        private readonly Option<string> _question = new("--question") { Description = "Question text.", Required = true };
        private readonly Option<string?> _language = new("--language") { Description = "Preferred response language (e.g. English, 中文)." };
        private readonly Option<bool> _wait = new("--wait") { Description = "Poll until the AI task completes or errors." };
        private readonly Option<int> _timeoutSeconds = new("--timeout-seconds") { Description = "Wait timeout in seconds when --wait is set (default: 120).", DefaultValueFactory = _ => 120 };
        protected override IEnumerable<Option> CommandOptions() => [_question, _language, _wait, _timeoutSeconds];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var queued = await client.AskAiAsync(new AskAiRequest
            {
                Question = context.GetValue(_question)!,
                Language = context.GetValue(_language)
            });

            if (!context.GetValue(_wait))
            {
                return queued;
            }

            var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(context.GetValue(_timeoutSeconds), 5, 600));
            while (true)
            {
                var status = await client.GetAiTaskStatusAsync(queued.TaskId);
                if (!string.Equals(status.Status, "Processing", StringComparison.OrdinalIgnoreCase) ||
                    DateTime.UtcNow >= deadline)
                {
                    return status;
                }
                await Task.Delay(TimeSpan.FromSeconds(1));
            }
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            if (result is AskAiResponse queued)
            {
                output.WriteLine($"AI Task {queued.TaskId} [{queued.Status}]");
                return;
            }

            WriteTaskStatus(output, (AiTaskStatusResponse)result);
        }
    }

    private sealed class StatusHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "status";
        protected override string Description => "Check the status and answer of an AI task.";

        private readonly Option<string> _taskId = new("--task-id") { Description = "AI task ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_taskId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetAiTaskStatusAsync(context.GetValue(_taskId)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteTaskStatus(output, (AiTaskStatusResponse)result);
    }

    private static void WriteTaskStatus(TextWriter output, AiTaskStatusResponse r)
    {
        output.WriteLine($"AI Task {r.TaskId} [{r.Status}]");
        if (!string.IsNullOrWhiteSpace(r.Answer)) output.WriteLine(r.Answer);
        if (!string.IsNullOrWhiteSpace(r.ErrorMessage)) output.WriteLine($"Error: {r.ErrorMessage}");
    }
}
