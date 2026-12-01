using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class RoleHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "role";
    protected override string Description => "Manage roles and inspect system permissions.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env),
        new PermissionsHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List all roles and their assigned permissions (requires CanReadRoles).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListRolesAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListRolesResponse)result;
            if (response.Roles.Count == 0)
            {
                output.WriteLine("No roles found.");
                return;
            }

            foreach (var role in response.Roles)
            {
                output.WriteLine(
                    $"{role.Id}  {role.Name} | Users: {CliParsingHelper.FmtInt(role.UserCount)} | Permissions: {CliParsingHelper.FmtInt(role.Permissions.Count)}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of a role including permissions and members (requires CanReadRoles).";

        private readonly Option<string> _id = new("--id") { Description = "Role ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetRoleAsync(context.GetValue(_id)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteRoleDetail(output, ((RoleResponse)result).Role);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a new role with optional permission claims (requires CanAddRoles).";

        private readonly Option<string> _name = new("--name") { Description = "Role name.", Required = true };
        private readonly Option<string[]?> _permissions = new("--permission")
        {
            Description = "Permission key(s) to assign (repeatable or comma-separated).",
            AllowMultipleArgumentsPerToken = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_name, _permissions];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateRoleAsync(new SaveRoleRequest
            {
                Name = context.GetValue(_name)!,
                Permissions = SplitValues(context.GetValue(_permissions))
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (RoleResponse)result;
            output.WriteLine(response.Message ?? "Role created.");
            WriteRoleDetail(output, response.Role);
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a role's name and/or permissions (requires CanEditRoles).";

        private readonly Option<string> _id = new("--id") { Description = "Role ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Updated role name (defaults to existing)." };
        private readonly Option<string[]?> _permissions = new("--permission")
        {
            Description = "Replacement permission key(s) (repeatable or comma-separated).",
            AllowMultipleArgumentsPerToken = true
        };
        private readonly Option<bool> _clearPermissions = new("--clear-permissions")
        {
            Description = "Remove all permissions from this role."
        };

        protected override IEnumerable<Option> CommandOptions() => [_id, _name, _permissions, _clearPermissions];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id)!;
            var existing = (await client.GetRoleAsync(id)).Role;
            var rawPerms = context.GetValue(_permissions);
            var clear = context.GetValue(_clearPermissions);

            if (clear && rawPerms is { Length: > 0 })
            {
                throw new ArgumentException("Cannot use --clear-permissions together with --permission.");
            }

            var permissions = clear
                ? []
                : rawPerms is { Length: > 0 }
                    ? SplitValues(rawPerms)
                    : existing.Permissions;

            return await client.UpdateRoleAsync(id, new SaveRoleRequest
            {
                Name = context.GetValue(_name) ?? existing.Name,
                Permissions = permissions
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (RoleResponse)result;
            output.WriteLine(response.Message ?? "Role updated.");
            WriteRoleDetail(output, response.Role);
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a role (requires CanDeleteRoles).";

        private readonly Option<string> _id = new("--id") { Description = "Role ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteRoleAsync(context.GetValue(_id)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Role deleted.");
    }

    private sealed class PermissionsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "permissions";
        protected override string Description => "List all system permission descriptors and usage counts (requires CanReadPermissions).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListPermissionsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListPermissionsResponse)result;
            foreach (var perm in response.Permissions)
            {
                output.WriteLine(
                    $"{perm.Key} | {perm.Name} | Roles: {CliParsingHelper.FmtInt(perm.RoleCount)} | Users: {CliParsingHelper.FmtInt(perm.UserCount)}");
            }
        }
    }

    private static List<string> SplitValues(string[]? raw)
    {
        if (raw == null || raw.Length == 0)
        {
            return [];
        }

        return raw
            .SelectMany(entry => entry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static void WriteRoleDetail(TextWriter output, RoleDto role)
    {
        output.WriteLine($"ID:          {role.Id}");
        output.WriteLine($"Name:        {role.Name}");
        output.WriteLine($"Users ({CliParsingHelper.FmtInt(role.UserCount)}):   {(role.Users.Count == 0 ? "(none)" : string.Join(", ", role.Users.Select(u => u.UserName)))}");
        output.WriteLine($"Permissions ({CliParsingHelper.FmtInt(role.Permissions.Count)}):");
        foreach (var permission in role.Permissions)
        {
            output.WriteLine($"  - {permission}");
        }
    }
}
