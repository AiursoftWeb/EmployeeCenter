using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class SshKeyHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "ssh-key";
    protected override string Description => "Manage your SSH public keys (or another user's keys with CanManageSshKeys).";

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
        protected override string Description => "List SSH keys for yourself (or --user-id with CanManageSshKeys).";

        private readonly Option<string?> _userId = new("--user-id") { Description = "Optional target user ID (requires CanManageSshKeys)." };
        protected override IEnumerable<Option> CommandOptions() => [_userId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListSshKeysAsync(context.GetValue(_userId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (SshKeyListResponse)result;
            output.WriteLine($"SSH Keys for {r.TargetUserDisplayName ?? r.TargetUserId} ({CliParsingHelper.FmtInt(r.Keys.Count)}):");
            if (r.Keys.Count == 0)
            {
                output.WriteLine("  (none)");
                return;
            }

            foreach (var k in r.Keys)
            {
                var preview = k.PublicKey.Length > 48 ? k.PublicKey[..48] + "..." : k.PublicKey;
                output.WriteLine($"  #{CliParsingHelper.FmtInt(k.Id)}  {k.Name} | {CliParsingHelper.FmtDateTime(k.CreationTime)} | {preview}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of an SSH key.";

        private readonly Option<int> _id = new("--id") { Description = "SSH key ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetSshKeyAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteKeyDetail(output, ((SshKeyDetailResponse)result).Key);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Add a new SSH public key (max 5 per user).";

        private readonly Option<string> _name = new("--name") { Description = "Friendly key label.", Required = true };
        private readonly Option<string?> _publicKey = new("--public-key") { Description = "SSH public key string." };
        private readonly Option<string?> _publicKeyFile = new("--public-key-file") { Description = "Path to local .pub file." };
        private readonly Option<string?> _userId = new("--user-id") { Description = "Optional target user ID (requires CanManageSshKeys)." };
        protected override IEnumerable<Option> CommandOptions() => [_name, _publicKey, _publicKeyFile, _userId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var keyText = await ResolvePublicKeyAsync(context.GetValue(_publicKey), context.GetValue(_publicKeyFile));
            return await client.CreateSshKeyAsync(new CreateSshKeyRequest
            {
                TargetUserId = context.GetValue(_userId),
                Name = context.GetValue(_name)!,
                PublicKey = keyText
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteKeyDetail(output, ((SshKeyDetailResponse)result).Key);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update an existing SSH public key.";

        private readonly Option<int> _id = new("--id") { Description = "SSH key ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Friendly key label." };
        private readonly Option<string?> _publicKey = new("--public-key") { Description = "SSH public key string." };
        private readonly Option<string?> _publicKeyFile = new("--public-key-file") { Description = "Path to local .pub file." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _name, _publicKey, _publicKeyFile];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetSshKeyAsync(id)).Key;
            var rawKey = context.GetValue(_publicKey);
            var keyFile = context.GetValue(_publicKeyFile);
            var keyText = rawKey != null || keyFile != null
                ? await ResolvePublicKeyAsync(rawKey, keyFile)
                : existing.PublicKey;

            return await client.UpdateSshKeyAsync(id, new UpdateSshKeyRequest
            {
                Name = context.GetValue(_name) ?? existing.Name,
                PublicKey = keyText
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteKeyDetail(output, ((SshKeyDetailResponse)result).Key);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete an SSH public key.";

        private readonly Option<int> _id = new("--id") { Description = "SSH key ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteSshKeyAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "SSH key deleted.");
    }

    private static async Task<string> ResolvePublicKeyAsync(string? inlineKey, string? keyFilePath)
    {
        if (!string.IsNullOrWhiteSpace(inlineKey) && !string.IsNullOrWhiteSpace(keyFilePath))
        {
            throw new ArgumentException("Specify either --public-key or --public-key-file, not both.");
        }

        if (!string.IsNullOrWhiteSpace(keyFilePath))
        {
            if (!File.Exists(keyFilePath))
            {
                throw new ArgumentException($"Public key file does not exist: {keyFilePath}");
            }

            var content = (await File.ReadAllTextAsync(keyFilePath)).Trim();
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new ArgumentException("Public key file is empty.");
            }

            return content;
        }

        if (string.IsNullOrWhiteSpace(inlineKey))
        {
            throw new ArgumentException("Either --public-key or --public-key-file is required.");
        }

        return inlineKey.Trim();
    }

    private static void WriteKeyDetail(TextWriter output, SshKeyDto k)
    {
        output.WriteLine($"SSH Key #{CliParsingHelper.FmtInt(k.Id)}: {k.Name}");
        output.WriteLine($"Owner: {k.OwnerDisplayName ?? "-"} ({k.OwnerId})");
        output.WriteLine($"Created: {CliParsingHelper.FmtDateTime(k.CreationTime)} UTC");
        output.WriteLine($"PublicKey: {k.PublicKey}");
    }
}
