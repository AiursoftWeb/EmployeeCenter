using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class MarketHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "market";
    protected override string Description => "Manage market channels.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List market channels.";

        private readonly Option<string?> _managerId = new("--manager-id") { Description = "Filter by manager user ID." };
        private readonly Option<string?> _search = new("--search") { Description = "Search by name, target audience, or description." };
        protected override IEnumerable<Option> CommandOptions() => [_managerId, _search];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListMarketChannelsAsync(context.GetValue(_managerId), context.GetValue(_search));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (MarketChannelListResponse)result;
            output.WriteLine($"Market Channels ({CliParsingHelper.FmtInt(r.MarketChannels.Count)}):");
            if (r.MarketChannels.Count == 0)
            {
                output.WriteLine("  (none)");
                return;
            }

            foreach (var m in r.MarketChannels)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(m.Id)} {m.Name} | Manager: {m.ManagerDisplayName ?? m.ManagerId} | Audience: {m.TargetAudience}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get market channel details.";

        private readonly Option<int> _id = new("--id") { Description = "Market channel ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetMarketChannelAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((MarketChannelDetailResponse)result).MarketChannel);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a market channel (requires CanManageMarketChannels).";

        private readonly Option<string> _name = new("--name") { Description = "Channel name.", Required = true };
        private readonly Option<string> _managerId = new("--manager-id") { Description = "Manager user ID.", Required = true };
        private readonly Option<string> _audience = new("--audience") { Description = "Target audience.", Required = true };
        private readonly Option<string?> _description = new("--description") { Description = "Description (Markdown)." };
        protected override IEnumerable<Option> CommandOptions() => [_name, _managerId, _audience, _description];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateMarketChannelAsync(new SaveMarketChannelRequest
            {
                Name = context.GetValue(_name)!,
                ManagerId = context.GetValue(_managerId)!,
                TargetAudience = context.GetValue(_audience)!,
                Description = context.GetValue(_description)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((MarketChannelDetailResponse)result).MarketChannel);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a market channel.";

        private readonly Option<int> _id = new("--id") { Description = "Market channel ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Channel name." };
        private readonly Option<string?> _managerId = new("--manager-id") { Description = "Manager user ID." };
        private readonly Option<string?> _audience = new("--audience") { Description = "Target audience." };
        private readonly Option<string?> _description = new("--description") { Description = "Description." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _name, _managerId, _audience, _description];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetMarketChannelAsync(id)).MarketChannel;
            return await client.UpdateMarketChannelAsync(id, new SaveMarketChannelRequest
            {
                Name = context.GetValue(_name) ?? existing.Name,
                ManagerId = context.GetValue(_managerId) ?? existing.ManagerId,
                TargetAudience = context.GetValue(_audience) ?? existing.TargetAudience,
                Description = context.GetValue(_description) ?? existing.Description
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((MarketChannelDetailResponse)result).MarketChannel);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a market channel.";

        private readonly Option<int> _id = new("--id") { Description = "Market channel ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteMarketChannelAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Market channel deleted.");
    }

    private static void WriteDetail(TextWriter output, MarketChannelDto m)
    {
        output.WriteLine($"Market Channel #{CliParsingHelper.FmtInt(m.Id)}: {m.Name}");
        output.WriteLine($"  Manager: {m.ManagerDisplayName ?? "-"} ({m.ManagerId})");
        output.WriteLine($"  Target Audience: {m.TargetAudience}");
        if (!string.IsNullOrWhiteSpace(m.Description)) output.WriteLine($"  Description: {m.Description}");
    }
}
