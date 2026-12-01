using System.CommandLine;
using Aiursoft.AiurProtocol;
using Aiursoft.AiurProtocol.Exceptions;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class LoginHandler(EmplCliEnvironment env) : ExecutableCommandHandlerBuilder
{
    protected override string Name => "login";
    protected override string Description => "Sign in to an EmployeeCenter server with a personal API key and save credentials locally.";

    private readonly Option<string?> _server = new("--server")
    {
        Description = "EmployeeCenter server URL, such as https://employee.aiursoft.com."
    };

    private readonly Option<string?> _apiKey = new("--api-key")
    {
        Description = "Personal API key. Prompted securely when omitted."
    };

    private readonly Option<bool> _json = new("--json")
    {
        Description = "Write machine-readable JSON output."
    };

    protected override IEnumerable<Option> GetCommandOptions() => [_server, _apiKey, _json];

    public override Command BuildAsCommand()
    {
        var command = base.BuildAsCommand();
        command.SetAction(async context =>
        {
            var rawKey = context.GetValue(_apiKey);
            try
            {
                await Execute(context);
                return 0;
            }
            catch (Exception exception) when (exception is
                AiurUnexpectedServerResponseException or
                AiurHttpResponseException or
                ArgumentException or
                IOException or
                UnauthorizedAccessException or
                HttpRequestException or
                OperationCanceledException)
            {
                var message = exception switch
                {
                    ArgumentException argument => argument.Message,
                    IOException or UnauthorizedAccessException =>
                        $"Cannot save authentication to {env.CredentialsFilePath}. Check file permissions.",
                    _ => "Login failed. Check the server URL, personal API key, and its expiry. Existing saved authentication was not changed."
                };
                if (!string.IsNullOrEmpty(rawKey))
                {
                    message = message.Replace(rawKey, "[redacted]", StringComparison.Ordinal);
                }

                context.InvocationConfiguration.Error.WriteLine($"Error: {message}");
                return 1;
            }
        });
        return command;
    }

    protected override async Task Execute(ParseResult context)
    {
        var output = context.InvocationConfiguration.Output;
        var json = context.GetValue(_json);

        var endpoint = context.GetValue(_server);
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            var suggested = env.GetEnvironmentVariable(EmplCredentials.ServerEnvVar) ?? "https://employee.aiursoft.com";
            if (!json)
            {
                output.Write($"EmployeeCenter server [{suggested}]: ");
            }

            var input = env.ReadLine() ?? throw new ArgumentException("Login cancelled: no server URL was entered.");
            endpoint = string.IsNullOrWhiteSpace(input) ? suggested : input;
        }

        endpoint = EmplCredentials.NormalizeEndpoint(endpoint);

        var key = context.GetValue(_apiKey)?.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            if (!json)
            {
                output.WriteLine($"Open {endpoint}/ApiKeys and create a personal API Key.");
                output.Write("Paste API Key (hidden): ");
            }

            key = env.ReadSecretLine();
            if (!json)
            {
                output.WriteLine();
            }
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Login cancelled: no API key was entered.");
        }

        var credentials = new EmplCredentials(endpoint, key);
        using var provider = EmplCommandHandler.CreateServiceProvider(credentials);
        var client = provider.GetRequiredService<EmployeeCenterApiClient>();
        var whoAmI = await client.WhoAmIAsync();

        await credentials.SaveAsync(env.CredentialsFilePath);

        if (json)
        {
            output.WriteLine(JsonConvert.SerializeObject(new
            {
                Endpoint = endpoint,
                CredentialsFile = env.CredentialsFilePath,
                whoAmI.UserId,
                whoAmI.UserName,
                whoAmI.DisplayName,
                whoAmI.Email,
                whoAmI.Roles,
                whoAmI.ApiKey
            }, Formatting.Indented, ProtocolSettings.JsonSettings));
            return;
        }

        output.WriteLine($"Logged in to {endpoint} as {whoAmI.DisplayName} ({whoAmI.Email}).");
        output.WriteLine($"Authentication saved to {env.CredentialsFilePath}.");
        output.WriteLine("Run 'empl whoami' to inspect your live roles and permissions.");
        if (!string.IsNullOrWhiteSpace(env.GetEnvironmentVariable(EmplCredentials.ServerEnvVar)) ||
            !string.IsNullOrWhiteSpace(env.GetEnvironmentVariable(EmplCredentials.ApiKeyEnvVar)))
        {
            output.WriteLine(
                $"Note: {EmplCredentials.ServerEnvVar} / {EmplCredentials.ApiKeyEnvVar} environment variables override saved authentication.");
        }
    }
}
