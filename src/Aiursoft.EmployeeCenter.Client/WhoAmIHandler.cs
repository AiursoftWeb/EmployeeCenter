using System.CommandLine;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class WhoAmIHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
{
    protected override string Name => "whoami";
    protected override string Description => "Show the authenticated user, live roles, permissions, and active API key.";

    protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
        await client.WhoAmIAsync();

    protected override void WriteHumanOutput(TextWriter output, object result)
    {
        var info = (WhoAmIResponse)result;
        output.WriteLine($"User:        {info.DisplayName} ({info.UserName})");
        output.WriteLine($"Email:       {info.Email}");
        output.WriteLine($"User ID:     {info.UserId}");
        if (!string.IsNullOrWhiteSpace(info.Title) || !string.IsNullOrWhiteSpace(info.JobLevel))
        {
            output.WriteLine($"Title/Level: {info.Title ?? "-"} / {info.JobLevel ?? "-"}");
        }

        output.WriteLine($"Roles:       {(info.Roles.Count > 0 ? string.Join(", ", info.Roles) : "(none)")}");
        output.WriteLine($"Permissions: {info.Permissions.Count}");
        foreach (var permission in info.Permissions)
        {
            output.WriteLine($"  - {permission}");
        }

        if (info.ApiKey != null)
        {
            output.WriteLine(
                $"API Key:     {info.ApiKey.Name} ({info.ApiKey.Prefix}...) | Calls: {info.ApiKey.TotalUses} | Expires: {info.ApiKey.ExpirationTime:yyyy-MM-dd HH:mm:ss} UTC");
        }
    }
}
