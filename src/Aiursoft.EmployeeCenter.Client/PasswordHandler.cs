using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class PasswordHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "password";
    protected override string Description => "Manage shared passwords and vault sharing permissions.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env),
        new ShareHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List your passwords and passwords shared with you (secrets are never returned in lists).";

        private readonly Option<bool> _all = new("--all") { Description = "Include all vault passwords (requires CanManageAnyPassword)." };
        protected override IEnumerable<Option> CommandOptions() => [_all];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListPasswordsAsync(context.GetValue(_all));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (PasswordListResponse)result;
            output.WriteLine($"My Passwords ({CliParsingHelper.FmtInt(r.MyPasswords.Count)}):");
            WriteSummaries(output, r.MyPasswords);
            output.WriteLine($"Shared With Me ({CliParsingHelper.FmtInt(r.SharedWithMe.Count)}):");
            WriteSummaries(output, r.SharedWithMe);
            if (r.AllPasswords.Count > 0)
            {
                output.WriteLine($"All Passwords ({CliParsingHelper.FmtInt(r.AllPasswords.Count)}):");
                WriteSummaries(output, r.AllPasswords);
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Decrypt and display a password entry you have access to.";

        private readonly Option<Guid> _id = new("--id") { Description = "Password ID (GUID).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetPasswordAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((PasswordDetailResponse)result).Password);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a new password entry (requires CanAddGlobalPassword).";

        private readonly Option<string> _title = new("--title") { Description = "Password entry title.", Required = true };
        private readonly Option<string?> _account = new("--account") { Description = "Account/username." };
        private readonly Option<string> _secret = new("--secret") { Description = "Secret value.", Required = true };
        private readonly Option<string?> _note = new("--note") { Description = "Optional note." };
        private readonly Option<string?> _file = new("--file") { Description = "Local attachment file to upload to password-attachments vault." };
        private readonly Option<string?> _filePath = new("--file-path") { Description = "Already uploaded vault attachment path." };
        private readonly Option<string?> _expirationDate = new("--expiration-date") { Description = "Optional expiration date (ISO 8601)." };
        protected override IEnumerable<Option> CommandOptions() => [_title, _account, _secret, _note, _file, _filePath, _expirationDate];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var attachmentPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "password-attachment", context.GetValue(_file), context.GetValue(_filePath));

            return await client.CreatePasswordAsync(new CreatePasswordRequest
            {
                Title = context.GetValue(_title)!,
                Account = context.GetValue(_account),
                Secret = context.GetValue(_secret)!,
                Note = context.GetValue(_note),
                FilePath = attachmentPath,
                ExpirationDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_expirationDate), "--expiration-date")
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((PasswordDetailResponse)result).Password);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a password entry (requires owner, CanManageAnyPassword, or Editable share).";

        private readonly Option<Guid> _id = new("--id") { Description = "Password ID (GUID).", Required = true };
        private readonly Option<string?> _title = new("--title") { Description = "Password entry title." };
        private readonly Option<string?> _account = new("--account") { Description = "Account/username." };
        private readonly Option<string?> _secret = new("--secret") { Description = "New secret value." };
        private readonly Option<string?> _note = new("--note") { Description = "New note." };
        private readonly Option<string?> _file = new("--file") { Description = "Local attachment file to upload." };
        private readonly Option<string?> _filePath = new("--file-path") { Description = "Remote vault attachment path." };
        private readonly Option<bool> _clearFile = new("--clear-file") { Description = "Remove attachment." };
        private readonly Option<string?> _expirationDate = new("--expiration-date") { Description = "Optional expiration date (ISO 8601)." };
        private readonly Option<bool> _clearExpirationDate = new("--clear-expiration-date") { Description = "Remove expiration date." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _title, _account, _secret, _note, _file, _filePath, _clearFile, _expirationDate, _clearExpirationDate];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetPasswordAsync(id)).Password;
            var attachmentPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client,
                "password-attachment",
                context.GetValue(_file),
                context.GetValue(_filePath),
                existing.FilePath,
                context.GetValue(_clearFile));

            var expirationDate = context.GetValue(_clearExpirationDate)
                ? (DateTime?)null
                : context.GetValue(_expirationDate) != null
                    ? CliParsingHelper.ParseUtcDateTime(context.GetValue(_expirationDate)!, "--expiration-date")
                    : existing.ExpirationDate;

            return await client.UpdatePasswordAsync(id, new UpdatePasswordRequest
            {
                Title = context.GetValue(_title) ?? existing.Title,
                Account = context.GetValue(_account) ?? existing.Account,
                Secret = context.GetValue(_secret) ?? existing.Secret,
                Note = context.GetValue(_note) ?? existing.Note,
                FilePath = attachmentPath,
                ExpirationDate = expirationDate
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((PasswordDetailResponse)result).Password);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a password entry (requires owner or CanManageAnyPassword).";

        private readonly Option<Guid> _id = new("--id") { Description = "Password ID (GUID).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeletePasswordAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Password deleted.");
    }

    private sealed class ShareHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "share";
        protected override string Description => "Manage user and role shares for a password entry.";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListSharesHandler(env),
            new AddShareHandler(env),
            new RemoveShareHandler(env)
        ];

        private sealed class ListSharesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List shares of a password entry.";

            private readonly Option<Guid> _passwordId = new("--password-id") { Description = "Password ID (GUID).", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_passwordId];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListPasswordSharesAsync(context.GetValue(_passwordId));

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var r = (PasswordShareListResponse)result;
                output.WriteLine($"Shares for '{r.PasswordTitle}' ({CliParsingHelper.FmtInt(r.Shares.Count)}):");
                if (r.Shares.Count == 0)
                {
                    output.WriteLine("  (none)");
                    return;
                }

                foreach (var s in r.Shares)
                {
                    var target = s.SharedWithUserId != null
                        ? $"User: {s.SharedWithUserDisplayName ?? s.SharedWithUserId}"
                        : $"Role: {s.SharedWithRoleName ?? s.SharedWithRoleId}";
                    output.WriteLine($"  {s.Id}  [{s.Permission}] {target}");
                }
            }
        }

        private sealed class AddShareHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "add";
            protected override string Description => "Share a password entry with a user or role.";

            private readonly Option<Guid> _passwordId = new("--password-id") { Description = "Password ID (GUID).", Required = true };
            private readonly Option<string?> _userId = new("--user-id") { Description = "Target user ID (mutually exclusive with --role-id)." };
            private readonly Option<string?> _roleId = new("--role-id") { Description = "Target role ID (mutually exclusive with --user-id)." };
            private readonly Option<string> _permission = new("--permission") { Description = "Share permission: ReadOnly or Editable (default: ReadOnly).", DefaultValueFactory = _ => "ReadOnly" };
            protected override IEnumerable<Option> CommandOptions() => [_passwordId, _userId, _roleId, _permission];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.AddPasswordShareAsync(context.GetValue(_passwordId), new AddPasswordShareRequest
                {
                    TargetUserId = context.GetValue(_userId),
                    TargetRoleId = context.GetValue(_roleId),
                    Permission = context.GetValue(_permission) ?? "ReadOnly"
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var s = ((PasswordShareDetailResponse)result).Share;
                output.WriteLine($"Added share {s.Id} [{s.Permission}].");
            }
        }

        private sealed class RemoveShareHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "remove";
            protected override string Description => "Remove a password share.";

            private readonly Option<Guid> _passwordId = new("--password-id") { Description = "Password ID (GUID).", Required = true };
            private readonly Option<Guid> _shareId = new("--share-id") { Description = "Share ID (GUID).", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_passwordId, _shareId];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.RemovePasswordShareAsync(context.GetValue(_passwordId), context.GetValue(_shareId));

            protected override void WriteHumanOutput(TextWriter output, object result) =>
                output.WriteLine(((AiurResponse)result).Message ?? "Password share removed.");
        }
    }

    private static void WriteSummaries(TextWriter output, List<PasswordSummaryDto> items)
    {
        if (items.Count == 0)
        {
            output.WriteLine("  (none)");
            return;
        }

        foreach (var p in items)
        {
            output.WriteLine($"  {p.Id}  [{p.Permission}] {p.Title} | Account: {p.Account ?? "-"} | Creator: {p.CreatorDisplayName ?? "-"} | Exp: {(p.ExpirationDate.HasValue ? CliParsingHelper.FmtDate(p.ExpirationDate.Value) : "-")}");
        }
    }

    private static void WriteDetail(TextWriter output, PasswordDetailDto p)
    {
        output.WriteLine($"Password: {p.Title} ({p.Id})");
        output.WriteLine($"Account: {p.Account ?? "-"}");
        output.WriteLine($"Secret: {p.Secret}");
        if (p.ExpirationDate.HasValue) output.WriteLine($"Expiration: {CliParsingHelper.FmtDate(p.ExpirationDate.Value)}");
        if (!string.IsNullOrWhiteSpace(p.Note)) output.WriteLine($"Note: {p.Note}");
        if (!string.IsNullOrWhiteSpace(p.DownloadUrl)) output.WriteLine($"Attachment URL: {p.DownloadUrl}");
        output.WriteLine($"Permission: {p.Permission} | CanManageShares: {p.CanManageShares} | Creator: {p.CreatorDisplayName ?? p.CreatorId}");
    }
}
