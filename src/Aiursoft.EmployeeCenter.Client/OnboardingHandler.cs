using System.CommandLine;
using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class OnboardingHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "onboarding";
    protected override string Description => "View and complete onboarding tasks, or manage onboarding templates.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new MineHandler(env),
        new StartHandler(env),
        new CompleteHandler(env),
        new ListHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env)
    ];

    private sealed class MineHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "mine";
        protected override string Description => "View your onboarding checklist and status.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetMyOnboardingAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (MyOnboardingResponse)result;
            output.WriteLine($"My Onboarding Progress: {CliParsingHelper.FmtInt(r.CompletedCount)}/{CliParsingHelper.FmtInt(r.TotalCount)}");
            foreach (var t in r.Tasks)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(t.Id)} (Order {CliParsingHelper.FmtInt(t.Order)}) [{t.Status}] {t.Title} | Link: {t.StartLink}");
            }
        }
    }

    private sealed class StartHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "start";
        protected override string Description => "Start an onboarding task.";

        private readonly Option<int> _id = new("--id") { Description = "Onboarding task ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.StartOnboardingTaskAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (OnboardingTaskActionResponse)result;
            output.WriteLine($"Task #{CliParsingHelper.FmtInt(r.TaskId)} started at {CliParsingHelper.FmtDateTime(r.StartTime)} UTC. Link: {r.StartLink}");
        }
    }

    private sealed class CompleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "complete";
        protected override string Description => "Complete a started onboarding task (after 30s cooldown).";

        private readonly Option<int> _id = new("--id") { Description = "Onboarding task ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CompleteOnboardingTaskAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (OnboardingTaskActionResponse)result;
            output.WriteLine($"Task #{CliParsingHelper.FmtInt(r.TaskId)} completed at {(r.CompletionTime.HasValue ? CliParsingHelper.FmtDateTime(r.CompletionTime.Value) : "-")} UTC.");
        }
    }

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List onboarding tasks and employee progress (requires CanManageOnboarding).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListOnboardingTasksAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (OnboardingAdminListResponse)result;
            output.WriteLine($"Onboarding Tasks ({CliParsingHelper.FmtInt(r.Tasks.Count)}):");
            foreach (var t in r.Tasks)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(t.Id)} (Order {CliParsingHelper.FmtInt(t.Order)}) {t.Title} | {CliParsingHelper.FmtInt(t.ExpectedDurationSeconds)}s | {t.StartLink}");
            }
            if (r.IncludesEmployeeProgress)
            {
                output.WriteLine($"Employee Progress ({CliParsingHelper.FmtInt(r.EmployeeProgresses.Count)}):");
                foreach (var p in r.EmployeeProgresses)
                {
                    output.WriteLine($"  - {p.DisplayName ?? p.UserId}: {CliParsingHelper.FmtInt(p.CompletedTasksCount)}/{CliParsingHelper.FmtInt(p.TotalTasksCount)} ({p.ProgressPercentage.ToString("F1", CultureInfo.InvariantCulture)}%)");
                }
            }
        }
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create an onboarding task template.";

        private readonly Option<int> _order = new("--order") { Description = "Display order.", DefaultValueFactory = _ => 0 };
        private readonly Option<int> _duration = new("--duration") { Description = "Expected duration in seconds.", DefaultValueFactory = _ => 300 };
        private readonly Option<string> _title = new("--title") { Description = "Task title.", Required = true };
        private readonly Option<string> _description = new("--description") { Description = "Task description.", Required = true };
        private readonly Option<string> _startLink = new("--start-link") { Description = "Task start URL or relative path.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_order, _duration, _title, _description, _startLink];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateOnboardingTaskAsync(new SaveOnboardingTaskRequest
            {
                Order = context.GetValue(_order),
                ExpectedDurationSeconds = context.GetValue(_duration),
                Title = context.GetValue(_title)!,
                Description = context.GetValue(_description)!,
                StartLink = context.GetValue(_startLink)!
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var t = ((OnboardingTaskDetailResponse)result).Task;
            output.WriteLine($"Onboarding Task #{CliParsingHelper.FmtInt(t.Id)} created: {t.Title}");
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update an onboarding task template.";

        private readonly Option<int> _id = new("--id") { Description = "Task ID.", Required = true };
        private readonly Option<int?> _order = new("--order") { Description = "Display order." };
        private readonly Option<int?> _duration = new("--duration") { Description = "Expected duration in seconds." };
        private readonly Option<string?> _title = new("--title") { Description = "Task title." };
        private readonly Option<string?> _description = new("--description") { Description = "Task description." };
        private readonly Option<string?> _startLink = new("--start-link") { Description = "Start URL." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _order, _duration, _title, _description, _startLink];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.ListOnboardingTasksAsync()).Tasks.FirstOrDefault(t => t.Id == id)
                ?? throw new ArgumentException($"Onboarding task #{id} not found.");
            return await client.UpdateOnboardingTaskAsync(id, new SaveOnboardingTaskRequest
            {
                Order = context.GetValue(_order) ?? existing.Order,
                ExpectedDurationSeconds = context.GetValue(_duration) ?? existing.ExpectedDurationSeconds,
                Title = context.GetValue(_title) ?? existing.Title,
                Description = context.GetValue(_description) ?? existing.Description,
                StartLink = context.GetValue(_startLink) ?? existing.StartLink
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var t = ((OnboardingTaskDetailResponse)result).Task;
            output.WriteLine($"Onboarding Task #{CliParsingHelper.FmtInt(t.Id)} updated: {t.Title}");
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete an onboarding task template.";

        private readonly Option<int> _id = new("--id") { Description = "Task ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteOnboardingTaskAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Onboarding task deleted.");
    }
}
