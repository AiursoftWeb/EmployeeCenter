using System.CommandLine;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class SettingHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "setting";
    protected override string Description => "Inspect and update EmployeeCenter global settings (requires CanManageGlobalSettings).";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new SetHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List all global settings (secrets are masked).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListGlobalSettingsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (GlobalSettingListResponse)result;
            output.WriteLine($"Global Settings ({CliParsingHelper.FmtInt(r.Settings.Count)}):");
            foreach (var s in r.Settings)
            {
                var displayVal = s.IsSecret
                    ? (s.IsConfigured ? "<secret:configured>" : "<secret:empty>")
                    : s.Value;
                var flags = s.IsOverriddenByConfig ? " [ENV-OVERRIDDEN]" : string.Empty;
                output.WriteLine($"  {s.Key} ({s.Type}){flags} = {displayVal}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get details of a single global setting.";

        private readonly Option<string> _key = new("--key") { Description = "Setting key.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_key];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetGlobalSettingAsync(context.GetValue(_key)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteSetting(output, ((GlobalSettingDetailResponse)result).Setting);
    }

    private sealed class SetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "set";
        protected override string Description => "Update a global setting value.";

        private readonly Option<string> _key = new("--key") { Description = "Setting key.", Required = true };
        private readonly Option<string> _value = new("--value") { Description = "New setting value.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_key, _value];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.UpdateGlobalSettingAsync(context.GetValue(_key)!, context.GetValue(_value)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteSetting(output, ((GlobalSettingDetailResponse)result).Setting);
    }

    private static void WriteSetting(TextWriter output, GlobalSettingDto s)
    {
        output.WriteLine($"{s.Key} ({s.Name}) [{s.Type}]");
        output.WriteLine($"  Description: {s.Description}");
        output.WriteLine($"  Value: {(s.IsSecret ? (s.IsConfigured ? "<secret:configured>" : "<secret:empty>") : s.Value)}");
        output.WriteLine($"  Configured: {s.IsConfigured} | OverriddenByConfig: {s.IsOverriddenByConfig}");
    }
}
