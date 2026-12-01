using System.CommandLine;
using Aiursoft.AiurProtocol;
using Aiursoft.CommandFramework.Framework;
using Newtonsoft.Json;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class LogoutHandler(EmplCliEnvironment env) : ExecutableCommandHandlerBuilder
{
    protected override string Name => "logout";
    protected override string Description => "Remove locally saved EmployeeCenter credentials.";

    private readonly Option<bool> _json = new("--json")
    {
        Description = "Write machine-readable JSON output."
    };

    protected override IEnumerable<Option> GetCommandOptions() => [_json];

    public override Command BuildAsCommand()
    {
        var command = base.BuildAsCommand();
        command.SetAction(async context =>
        {
            try
            {
                await Execute(context);
                return 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                context.InvocationConfiguration.Error.WriteLine(
                    $"Error: Cannot remove saved authentication at {env.CredentialsFilePath}. Check file permissions.");
                return 1;
            }
        });
        return command;
    }

    protected override Task Execute(ParseResult context)
    {
        var removed = EmplCredentials.Delete(env.CredentialsFilePath);
        var output = context.InvocationConfiguration.Output;
        if (context.GetValue(_json))
        {
            output.WriteLine(JsonConvert.SerializeObject(new
            {
                Removed = removed,
                CredentialsFile = env.CredentialsFilePath
            }, Formatting.Indented, ProtocolSettings.JsonSettings));
            return Task.CompletedTask;
        }

        output.WriteLine(removed
            ? $"Removed saved authentication from {env.CredentialsFilePath}."
            : $"No saved authentication found at {env.CredentialsFilePath}.");
        return Task.CompletedTask;
    }
}
