using System.CommandLine;
using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class JobHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "job";
    protected override string Description => "Inspect, manually trigger, and cancel background jobs (requires CanViewBackgroundJobs).";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new TriggerHandler(env),
        new CancelHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List registered background jobs and recent execution runs.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListBackgroundJobsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (BackgroundJobsResponse)result;
            output.WriteLine($"Registered Jobs ({CliParsingHelper.FmtInt(r.RegisteredJobs.Count)}):");
            foreach (var j in r.RegisteredJobs)
            {
                var schedule = j.PeriodSeconds.HasValue
                    ? $"Every {j.PeriodSeconds.Value.ToString("F0", CultureInfo.InvariantCulture)}s"
                    : "Manual";
                var lastRun = j.LastRunAt.HasValue ? CliParsingHelper.FmtDateTime(j.LastRunAt.Value) + " UTC" : "Never";
                output.WriteLine($"  {j.JobTypeName} ({j.Name}) | {schedule} | LastRun: {lastRun}");
            }

            output.WriteLine($"Recent Runs ({CliParsingHelper.FmtInt(r.RecentRuns.Count)}):");
            foreach (var run in r.RecentRuns)
            {
                output.WriteLine($"  {run.JobId} [{run.Status}] {run.ServiceTypeName} ({run.QueueName}) | Queued: {CliParsingHelper.FmtDateTime(run.QueuedAt)} UTC");
            }
        }
    }

    private sealed class TriggerHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "trigger";
        protected override string Description => "Manually enqueue a registered background job.";

        private readonly Option<string> _name = new("--job") { Description = "Registered job type name.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_name];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.TriggerBackgroundJobAsync(context.GetValue(_name)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Job triggered.");
    }

    private sealed class CancelHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "cancel";
        protected override string Description => "Cancel a pending background job by GUID.";

        private readonly Option<Guid> _id = new("--id") { Description = "Background job run GUID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CancelBackgroundJobAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Cancellation requested.");
    }
}
