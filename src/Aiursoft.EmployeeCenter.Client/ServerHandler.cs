using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class ServerHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "server";
    protected override string Description => "Manage infrastructure servers and hosting providers.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new RetireHandler(env),
        new ProviderHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List registered servers (requires CanViewInfrastructure).";

        private readonly Option<bool> _includeRetired = new("--include-retired") { Description = "Include retired servers." };
        protected override IEnumerable<Option> CommandOptions() => [_includeRetired];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListServersAsync(context.GetValue(_includeRetired));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ServerListResponse)result;
            if (response.Servers.Count == 0)
            {
                output.WriteLine("No servers found.");
                return;
            }

            foreach (var s in response.Servers)
            {
                var state = s.RetiredAt.HasValue ? "Retired" : "Active";
                output.WriteLine(
                    $"#{CliParsingHelper.FmtInt(s.Id)}  [{state}] {s.Hostname ?? "-"} | IPv4: {s.ServerIp ?? "-"} | IPv6: {s.Ipv6Address ?? "-"} | Services: {CliParsingHelper.FmtInt(s.AssociatedServiceCount)}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of a server (requires CanViewInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Server ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetServerAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServerDetail(output, ((ServerDetailResponse)result).Server);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Register a new server (requires CanManageInfrastructure).";

        private readonly Option<string?> _hostname = new("--hostname") { Description = "Server hostname." };
        private readonly Option<string?> _ip = new("--ip") { Description = "Server IPv4 address." };
        private readonly Option<string?> _ipv6 = new("--ipv6") { Description = "Server IPv6 address." };
        private readonly Option<string?> _detailLink = new("--detail-link") { Description = "Management or console URL." };
        private readonly Option<string?> _notes = new("--notes") { Description = "Markdown notes." };
        private readonly Option<int?> _locationId = new("--location-id") { Description = "Location ID." };
        private readonly Option<string?> _ownerId = new("--owner-id") { Description = "Technical owner user ID." };
        private readonly Option<int?> _providerId = new("--provider-id") { Description = "Provider ID." };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Company entity ID." };

        protected override IEnumerable<Option> CommandOptions() =>
            [_hostname, _ip, _ipv6, _detailLink, _notes, _locationId, _ownerId, _providerId, _companyEntityId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateServerAsync(new CreateServerRequest
            {
                Hostname = context.GetValue(_hostname),
                ServerIp = context.GetValue(_ip),
                Ipv6Address = context.GetValue(_ipv6),
                DetailLink = context.GetValue(_detailLink),
                NotesMarkdown = context.GetValue(_notes),
                LocationId = context.GetValue(_locationId),
                TechnicalOwnerId = context.GetValue(_ownerId),
                ProviderId = context.GetValue(_providerId),
                CompanyEntityId = context.GetValue(_companyEntityId)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServerDetail(output, ((ServerDetailResponse)result).Server);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a server (requires CanManageInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Server ID.", Required = true };
        private readonly Option<string?> _hostname = new("--hostname") { Description = "Server hostname." };
        private readonly Option<string?> _ip = new("--ip") { Description = "Server IPv4 address." };
        private readonly Option<string?> _ipv6 = new("--ipv6") { Description = "Server IPv6 address." };
        private readonly Option<string?> _detailLink = new("--detail-link") { Description = "Management URL." };
        private readonly Option<string?> _notes = new("--notes") { Description = "Markdown notes." };
        private readonly Option<int?> _locationId = new("--location-id") { Description = "Location ID." };
        private readonly Option<string?> _ownerId = new("--owner-id") { Description = "Technical owner user ID." };
        private readonly Option<int?> _providerId = new("--provider-id") { Description = "Provider ID." };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Company entity ID." };

        protected override IEnumerable<Option> CommandOptions() =>
            [_id, _hostname, _ip, _ipv6, _detailLink, _notes, _locationId, _ownerId, _providerId, _companyEntityId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetServerAsync(id)).Server;
            return await client.UpdateServerAsync(id, new UpdateServerRequest
            {
                Hostname = context.GetValue(_hostname) ?? existing.Hostname,
                ServerIp = context.GetValue(_ip) ?? existing.ServerIp,
                Ipv6Address = context.GetValue(_ipv6) ?? existing.Ipv6Address,
                DetailLink = context.GetValue(_detailLink) ?? existing.DetailLink,
                NotesMarkdown = context.GetValue(_notes) ?? existing.NotesMarkdown,
                LocationId = context.GetValue(_locationId) ?? existing.LocationId,
                TechnicalOwnerId = context.GetValue(_ownerId) ?? existing.TechnicalOwnerId,
                ProviderId = context.GetValue(_providerId) ?? existing.ProviderId,
                CompanyEntityId = context.GetValue(_companyEntityId) ?? existing.CompanyEntityId,
                ConcurrencyToken = existing.ConcurrencyToken
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServerDetail(output, ((ServerDetailResponse)result).Server);
    }

    private sealed class RetireHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "retire";
        protected override string Description => "Soft-retire a server with no active services (requires CanManageInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Server ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetServerAsync(id)).Server;
            return await client.RetireServerAsync(id, existing.ConcurrencyToken);
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServerDetail(output, ((ServerDetailResponse)result).Server);
    }

    private sealed class ProviderHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "provider";
        protected override string Description => "Manage server hosting providers.";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListProvidersHandler(env),
            new CreateProviderHandler(env),
            new DeleteProviderHandler(env)
        ];

        private sealed class ListProvidersHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List hosting providers (requires CanViewInfrastructure).";

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListProvidersAsync();

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (ProviderListResponse)result;
                if (response.Providers.Count == 0)
                {
                    output.WriteLine("No providers found.");
                    return;
                }

                foreach (var p in response.Providers)
                {
                    output.WriteLine($"#{CliParsingHelper.FmtInt(p.Id)}  {p.Name} (Servers: {CliParsingHelper.FmtInt(p.ServerCount)})");
                }
            }
        }

        private sealed class CreateProviderHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create a hosting provider (requires CanManageInfrastructure).";

            private readonly Option<string> _name = new("--name") { Description = "Provider name.", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_name];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateProviderAsync(new CreateProviderRequest { Name = context.GetValue(_name)! });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var p = ((ProviderResponse)result).Provider;
                output.WriteLine($"Created provider #{CliParsingHelper.FmtInt(p.Id)}: {p.Name}");
            }
        }

        private sealed class DeleteProviderHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "delete";
            protected override string Description => "Delete an unused hosting provider (requires CanManageInfrastructure).";

            private readonly Option<int> _id = new("--id") { Description = "Provider ID.", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_id];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.DeleteProviderAsync(context.GetValue(_id));

            protected override void WriteHumanOutput(TextWriter output, object result) =>
                output.WriteLine(((AiurResponse)result).Message ?? "Provider deleted.");
        }
    }

    private static void WriteServerDetail(TextWriter output, ServerDto s)
    {
        output.WriteLine($"Server #{CliParsingHelper.FmtInt(s.Id)}: {s.Hostname ?? "(no hostname)"}");
        output.WriteLine($"State: {(s.RetiredAt.HasValue ? $"Retired at {CliParsingHelper.FmtDateTime(s.RetiredAt.Value)}" : "Active")}");
        output.WriteLine($"IPv4: {s.ServerIp ?? "-"} | IPv6: {s.Ipv6Address ?? "-"}");
        output.WriteLine($"Provider: {s.ProviderName ?? "-"} | Location: {s.LocationName ?? "-"}");
        output.WriteLine($"Owner: {s.TechnicalOwnerDisplayName ?? "-"} | Company: {s.CompanyEntityName ?? "-"}");
        output.WriteLine($"Associated Active Services: {CliParsingHelper.FmtInt(s.AssociatedServiceCount)}");
        if (!string.IsNullOrWhiteSpace(s.DetailLink)) output.WriteLine($"Link: {s.DetailLink}");
        if (!string.IsNullOrWhiteSpace(s.NotesMarkdown)) output.WriteLine($"Notes: {s.NotesMarkdown}");
    }
}
