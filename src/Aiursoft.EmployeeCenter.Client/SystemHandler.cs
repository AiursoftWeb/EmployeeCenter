using System.CommandLine;
using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class SystemHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "system";
    protected override string Description => "Inspect runtime/database system context and trigger controlled shutdown.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new InfoHandler(env),
        new ShutdownHandler(env)
    ];

    private sealed class InfoHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "info";
        protected override string Description => "Show server runtime metrics, EF Core table counts, and migration status (requires CanViewSystemContext).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetSystemInfoAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (SystemInfoResponse)result;
            var rt = r.Runtime;
            output.WriteLine($"Runtime: {rt.DotNetVersion} on {rt.OsDescription} ({rt.OsArchitecture})");
            output.WriteLine($"  Host: {rt.MachineName} | Env: {rt.EnvironmentName} | Container: {rt.IsInContainer} | PID: {CliParsingHelper.FmtInt(rt.ProcessId)}");
            output.WriteLine($"  Memory: WorkingSet={rt.WorkingSetMb.ToString("F2", CultureInfo.InvariantCulture)} MB, GC={rt.GcTotalMemoryMb.ToString("F2", CultureInfo.InvariantCulture)} MB ({rt.GcMode}), Threads={CliParsingHelper.FmtInt(rt.ThreadCount)}");
            output.WriteLine($"  Migrations: Applied={CliParsingHelper.FmtInt(r.AppliedMigrations.Count)}/{CliParsingHelper.FmtInt(r.TotalDefinedMigrations)}, Pending={CliParsingHelper.FmtInt(r.PendingMigrations.Count)}");
            output.WriteLine($"  Tables ({CliParsingHelper.FmtInt(r.TableCounts.Count)}):");
            foreach (var kv in r.TableCounts.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                output.WriteLine($"    - {kv.Key}: {kv.Value.ToString(CultureInfo.InvariantCulture)}");
            }
        }
    }

    private sealed class ShutdownHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "shutdown";
        protected override string Description => "Stop the EmployeeCenter application process (requires CanRebootThisApp and --confirm).";

        private readonly Option<bool> _confirm = new("--confirm") { Description = "Explicit confirmation required to initiate server shutdown." };
        protected override IEnumerable<Option> CommandOptions() => [_confirm];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            if (!context.GetValue(_confirm))
            {
                throw new ArgumentException("Refusing to shut down the server without --confirm.");
            }
            return await client.ShutdownSystemAsync();
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Application shutdown initiated.");
    }
}
