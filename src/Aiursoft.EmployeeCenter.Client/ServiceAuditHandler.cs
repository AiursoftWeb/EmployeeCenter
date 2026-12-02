using System.CommandLine;
using System.Globalization;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class ServiceAuditHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "service-audit";
    protected override string Description => "Inspect DNS & service availability audit status, scope settings, and trigger audits.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new StatusHandler(env),
        new SettingsHandler(env),
        new SetSettingsHandler(env),
        new RefreshHandler(env)
    ];

    private sealed class StatusHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "status";
        protected override string Description => "Show latest service audit report and recent runs (requires CanViewServiceAudit).";

        private readonly Option<int> _historyCount = new("--history-count") { Description = "Number of recent runs to include (1-100, default: 20).", DefaultValueFactory = _ => 20 };
        protected override IEnumerable<Option> CommandOptions() => [_historyCount];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetServiceAuditStatusAsync(context.GetValue(_historyCount));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (ServiceAuditStatusResponse)result;
            output.WriteLine($"Initialized: {r.IsInitialized} | Configured: {r.IsConfigured}");
            if (!string.IsNullOrWhiteSpace(r.ErrorMessage)) output.WriteLine($"Error: {r.ErrorMessage}");
            if (r.LastAttemptedAt.HasValue) output.WriteLine($"Last Attempted: {CliParsingHelper.FmtDateTime(r.LastAttemptedAt.Value)} UTC");
            if (r.LastSuccessfulAt.HasValue) output.WriteLine($"Last Successful: {CliParsingHelper.FmtDateTime(r.LastSuccessfulAt.Value)} UTC");

            if (r.Report != null)
            {
                var rep = r.Report;
                output.WriteLine(
                    $"Report: Zones={CliParsingHelper.FmtInt(rep.ZoneCount)}, Records={CliParsingHelper.FmtInt(rep.RecordCount)}, Hostnames={CliParsingHelper.FmtInt(rep.AuditedHostnameCount)}, Availability={CliParsingHelper.FmtInt(rep.AvailabilityHealthyCount)}/{CliParsingHelper.FmtInt(rep.AvailabilityCheckedCount)}");
                output.WriteLine(
                    $"Issues: Critical={CliParsingHelper.FmtInt(rep.CriticalCount)}, Error={CliParsingHelper.FmtInt(rep.ErrorCount)}, Warning={CliParsingHelper.FmtInt(rep.WarningCount)}, Info={CliParsingHelper.FmtInt(rep.InfoCount)}");
                foreach (var issue in rep.Issues)
                {
                    output.WriteLine($"  - [{issue.Severity}] {issue.Domain} ({issue.Type}): {issue.Details}");
                }
            }

            if (r.RecentRuns.Count > 0)
            {
                output.WriteLine($"Recent Runs ({CliParsingHelper.FmtInt(r.RecentRuns.Count)}):");
                foreach (var run in r.RecentRuns)
                {
                    output.WriteLine(
                        $"  - #{run.Id.ToString(CultureInfo.InvariantCulture)} [{run.Status}] Requested: {CliParsingHelper.FmtDateTime(run.RequestedAt)} | C:{CliParsingHelper.FmtInt(run.CriticalCount)} E:{CliParsingHelper.FmtInt(run.ErrorCount)} W:{CliParsingHelper.FmtInt(run.WarningCount)}");
                }
            }
        }
    }

    private sealed class SettingsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "settings";
        protected override string Description => "View service audit scope settings (requires CanViewServiceAudit and CanManageInfrastructure).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetServiceAuditSettingsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var s = (ServiceAuditSettingsResponse)result;
            output.WriteLine($"AuditAllZones: {s.AuditAllZones} | OverriddenByConfig: {s.IsOverriddenByConfig} | ZonesUnavailable: {s.ZonesUnavailable}");
            output.WriteLine($"IncludedZones ({CliParsingHelper.FmtInt(s.IncludedZones.Count)}): {(s.IncludedZones.Count == 0 ? "-" : string.Join(", ", s.IncludedZones))}");
            output.WriteLine($"ExcludedDomains ({CliParsingHelper.FmtInt(s.ExcludedDomains.Count)}): {(s.ExcludedDomains.Count == 0 ? "-" : string.Join(", ", s.ExcludedDomains))}");
        }
    }

    private sealed class SetSettingsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "set-settings";
        protected override string Description => "Update service audit scope settings (requires CanViewServiceAudit and CanManageInfrastructure).";

        private readonly Option<bool> _auditAllZones = new("--audit-all-zones") { Description = "Whether to audit all Cloudflare zones (true/false).", DefaultValueFactory = _ => true };
        private readonly Option<string[]?> _includedZones = new("--include-zone")
        {
            Description = "Included zone(s) when --audit-all-zones is false (repeatable or comma-separated).",
            AllowMultipleArgumentsPerToken = true
        };
        private readonly Option<string[]?> _excludedDomains = new("--exclude-domain")
        {
            Description = "Excluded domain(s) (repeatable or comma-separated).",
            AllowMultipleArgumentsPerToken = true
        };
        protected override IEnumerable<Option> CommandOptions() => [_auditAllZones, _includedZones, _excludedDomains];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.UpdateServiceAuditSettingsAsync(new UpdateServiceAuditSettingsRequest
            {
                AuditAllZones = context.GetValue(_auditAllZones),
                IncludedZones = SplitList(context.GetValue(_includedZones)),
                ExcludedDomains = SplitList(context.GetValue(_excludedDomains))
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var s = (ServiceAuditSettingsResponse)result;
            output.WriteLine($"Service audit settings updated. AuditAllZones={s.AuditAllZones}, IncludedZones={CliParsingHelper.FmtInt(s.IncludedZones.Count)}, ExcludedDomains={CliParsingHelper.FmtInt(s.ExcludedDomains.Count)}");
        }
    }

    private sealed class RefreshHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "refresh";
        protected override string Description => "Queue and trigger a fresh service audit run (requires CanRunServiceAudit).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RefreshServiceAuditAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (TriggerServiceAuditResponse)result;
            output.WriteLine($"Service audit run queued (RunId #{r.RunId.ToString(CultureInfo.InvariantCulture)}).");
        }
    }

    private static List<string> SplitList(string[]? values)
    {
        if (values == null || values.Length == 0)
        {
            return [];
        }

        return values
            .SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToList();
    }
}
