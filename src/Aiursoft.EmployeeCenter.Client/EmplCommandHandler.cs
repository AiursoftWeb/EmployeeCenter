using System.CommandLine;
using System.Net;
using Aiursoft.AiurProtocol;
using Aiursoft.AiurProtocol.Exceptions;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

namespace Aiursoft.EmployeeCenter.Client;

public abstract class EmplCommandHandler(EmplCliEnvironment env) : ExecutableCommandHandlerBuilder
{
    private readonly Option<string?> _server = new("--server")
    {
        Description = $"EmployeeCenter server URL (defaults to {EmplCredentials.ServerEnvVar} or saved login)."
    };

    private readonly Option<string?> _apiKey = new("--api-key")
    {
        Description = $"Personal API key (defaults to {EmplCredentials.ApiKeyEnvVar} or saved login)."
    };

    private readonly Option<bool> _json = new("--json")
    {
        Description = "Write machine-readable JSON output."
    };

    protected EmplCliEnvironment EnvironmentContext => env;

    protected sealed override IEnumerable<Option> GetCommandOptions() => [_server, _apiKey, _json, .. CommandOptions()];

    protected virtual IEnumerable<Option> CommandOptions() => [];

    protected abstract Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context);

    protected abstract void WriteHumanOutput(TextWriter output, object result);

    public override Command BuildAsCommand()
    {
        var command = base.BuildAsCommand();
        command.SetAction(async context =>
        {
            string? resolvedKey = null;
            try
            {
                var credentials = EmplCredentials.Resolve(
                    context.GetValue(_server),
                    context.GetValue(_apiKey),
                    env);
                resolvedKey = credentials.ApiKey;
                await ExecuteWithCredentialsAsync(context, credentials);
                return 0;
            }
            catch (Exception exception) when (exception is
                AiurUnexpectedServerResponseException or
                AiurHttpResponseException or
                ArgumentException or
                HttpRequestException or
                InvalidDataException or
                IOException or
                UnauthorizedAccessException or
                OperationCanceledException)
            {
                var message = FormatErrorMessage(exception);
                if (!string.IsNullOrEmpty(resolvedKey))
                {
                    message = message.Replace(resolvedKey, "[redacted]", StringComparison.Ordinal);
                }

                context.InvocationConfiguration.Error.WriteLine($"Error: {message}");
                return 1;
            }
        });
        return command;
    }

    protected sealed override async Task Execute(ParseResult context)
    {
        var credentials = EmplCredentials.Resolve(
            context.GetValue(_server),
            context.GetValue(_apiKey),
            env);
        await ExecuteWithCredentialsAsync(context, credentials);
    }

    private async Task ExecuteWithCredentialsAsync(ParseResult context, EmplCredentials credentials)
    {
        using var provider = CreateServiceProvider(credentials);
        var client = provider.GetRequiredService<EmployeeCenterApiClient>();
        var result = await InvokeAsync(client, context);

        var output = context.InvocationConfiguration.Output;
        if (context.GetValue(_json))
        {
            output.WriteLine(JsonConvert.SerializeObject(result, Formatting.Indented, ProtocolSettings.JsonSettings));
            return;
        }

        WriteHumanOutput(output, result);
    }

    internal static ServiceProvider CreateServiceProvider(EmplCredentials credentials)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEmployeeCenterSdk(credentials.Endpoint);
        services.AddScoped<IEmployeeCenterAccessTokenProvider>(_ => new StaticTokenProvider(credentials.ApiKey));
        services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false
        });
        return services.BuildServiceProvider();
    }

    internal static string FormatErrorMessage(Exception exception) => exception switch
    {
        AiurBadApiInputException input =>
            $"{input.Response.Code} ({(int)input.Response.Code}): {input.Message}" +
            (input.Reasons.Any() ? " " + string.Join("; ", input.Reasons) : string.Empty),
        AiurUnexpectedServerResponseException response =>
            $"{response.Response.Code} ({(int)response.Response.Code}): {response.Response.Message ?? response.Message}",
        AiurHttpResponseException { StatusCode: HttpStatusCode.Unauthorized } =>
            "Authentication failed. Check your personal API key and its expiry.",
        AiurHttpResponseException { StatusCode: HttpStatusCode.Forbidden } =>
            "Access denied. Your account lacks permission for this operation.",
        AiurHttpResponseException http =>
            $"Server returned HTTP {(int)http.StatusCode} ({http.StatusCode}).",
        ArgumentException argument => argument.Message,
        InvalidDataException invalidData => invalidData.Message,
        HttpRequestException httpRequest => httpRequest.Message,
        IOException io => $"File I/O error: {io.Message}",
        UnauthorizedAccessException => "File permission error. Check the local path and permissions.",
        OperationCanceledException => "The request timed out or was cancelled.",
        _ => "Request failed."
    };

    private sealed class StaticTokenProvider(string apiKey) : IEmployeeCenterAccessTokenProvider
    {
        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(apiKey);
    }
}
