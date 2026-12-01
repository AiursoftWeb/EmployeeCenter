using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class UserHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "user";
    protected override string Description => "Search and manage employees, profiles, reporting lines, and promotions.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new SearchHandler(env),
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new SetRolesHandler(env),
        new DeleteHandler(env),
        new UpdateProfileHandler(env),
        new ReportLineHandler(env),
        new PromotionsHandler(env),
        new PromoteHandler(env)
    ];

    private sealed class SearchHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "search";
        protected override string Description => "Search employees by display name, username, or email.";

        private readonly Option<string?> _query = new("--query") { Description = "Optional search term." };
        private readonly Option<int> _page = new("--page") { Description = "Page number (default 1).", DefaultValueFactory = _ => 1 };
        private readonly Option<int> _pageSize = new("--page-size") { Description = "Page size (1..100, default 20).", DefaultValueFactory = _ => 20 };

        protected override IEnumerable<Option> CommandOptions() => [_query, _page, _pageSize];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.SearchUsersAsync(
                context.GetValue(_query),
                context.GetValue(_page),
                context.GetValue(_pageSize));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (SearchUsersResponse)result;
            output.WriteLine($"Total matches: {CliParsingHelper.FmtInt(response.TotalCount)} (showing {CliParsingHelper.FmtInt(response.Users.Count)})");
            foreach (var user in response.Users)
            {
                WriteSummaryLine(output, user);
            }
        }
    }

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List all employees (requires CanReadUsers).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListUsersAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListUsersResponse)result;
            if (response.Users.Count == 0)
            {
                output.WriteLine("No users found.");
                return;
            }

            foreach (var user in response.Users)
            {
                WriteSummaryLine(output, user);
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details for a user (self or requires CanReadUsers).";

        private readonly Option<string> _id = new("--id") { Description = "User ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetUserAsync(context.GetValue(_id)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteUserDetail(output, ((UserDetailResponse)result).User);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a new employee account (requires CanAddUsers).";

        private readonly Option<string> _userName = new("--username") { Description = "Login username.", Required = true };
        private readonly Option<string> _displayName = new("--display-name") { Description = "Display name (2..30 chars).", Required = true };
        private readonly Option<string> _email = new("--email") { Description = "Email address.", Required = true };
        private readonly Option<string> _password = new("--password") { Description = "Initial password (min 6 chars).", Required = true };
        private readonly Option<string?> _jobLevel = new("--job-level") { Description = "Job level (e.g. P6)." };
        private readonly Option<string?> _title = new("--title") { Description = "Job title." };
        private readonly Option<string?> _legalName = new("--legal-name") { Description = "Legal name." };
        private readonly Option<string?> _phone = new("--phone") { Description = "Phone number." };
        private readonly Option<decimal> _baseSalary = new("--base-salary") { Description = "Base monthly salary." };
        private readonly Option<string?> _bankAccount = new("--bank-account") { Description = "Bank card / account number." };
        private readonly Option<string?> _bankName = new("--bank-name") { Description = "Bank name." };
        private readonly Option<string?> _bankAccountName = new("--bank-account-name") { Description = "Bank account holder name." };
        private readonly Option<string?> _managerId = new("--manager-id") { Description = "Manager user ID." };
        private readonly Option<int?> _signingEntityId = new("--signing-entity-id") { Description = "Signing company entity ID." };
        private readonly Option<string?> _creationTime = new("--creation-time") { Description = "Hire/creation time (ISO 8601 UTC)." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _userName, _displayName, _email, _password, _jobLevel, _title, _legalName, _phone,
            _baseSalary, _bankAccount, _bankName, _bankAccountName, _managerId, _signingEntityId, _creationTime
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var request = new CreateUserRequest
            {
                UserName = context.GetValue(_userName)!,
                DisplayName = context.GetValue(_displayName)!,
                Email = context.GetValue(_email)!,
                Password = context.GetValue(_password)!,
                CreationTime = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_creationTime), "--creation-time"),
                JobLevel = context.GetValue(_jobLevel),
                Title = context.GetValue(_title),
                LegalName = context.GetValue(_legalName),
                PhoneNumber = context.GetValue(_phone),
                BaseSalary = context.GetValue(_baseSalary),
                BankAccount = context.GetValue(_bankAccount),
                BankName = context.GetValue(_bankName),
                BankAccountName = context.GetValue(_bankAccountName),
                ManagerId = context.GetValue(_managerId),
                SigningEntityId = context.GetValue(_signingEntityId)
            };

            return await client.CreateUserAsync(request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (UserDetailResponse)result;
            output.WriteLine(response.Message ?? "User created.");
            WriteUserDetail(output, response.User);
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update an employee's details (requires CanEditAndViewDetailsOfUsers).";

        private readonly Option<string> _id = new("--id") { Description = "User ID.", Required = true };
        private readonly Option<string?> _userName = new("--username") { Description = "Updated username." };
        private readonly Option<string?> _displayName = new("--display-name") { Description = "Updated display name." };
        private readonly Option<string?> _email = new("--email") { Description = "Updated email address." };
        private readonly Option<string?> _password = new("--password") { Description = "New password (optional reset)." };
        private readonly Option<string?> _jobLevel = new("--job-level") { Description = "Updated job level." };
        private readonly Option<string?> _title = new("--title") { Description = "Updated job title." };
        private readonly Option<string?> _legalName = new("--legal-name") { Description = "Updated legal name." };
        private readonly Option<string?> _phone = new("--phone") { Description = "Updated phone number." };
        private readonly Option<decimal?> _baseSalary = new("--base-salary") { Description = "Updated base salary." };
        private readonly Option<string?> _bankAccount = new("--bank-account") { Description = "Updated bank account number." };
        private readonly Option<string?> _bankName = new("--bank-name") { Description = "Updated bank name." };
        private readonly Option<string?> _bankAccountName = new("--bank-account-name") { Description = "Updated bank account holder name." };
        private readonly Option<string?> _managerId = new("--manager-id") { Description = "Updated manager user ID." };
        private readonly Option<bool> _clearManager = new("--clear-manager") { Description = "Clear the user's manager." };
        private readonly Option<int?> _signingEntityId = new("--signing-entity-id") { Description = "Updated signing company entity ID." };
        private readonly Option<bool> _clearSigningEntity = new("--clear-signing-entity") { Description = "Clear the user's signing company entity." };
        private readonly Option<string?> _avatarPath = new("--avatar-path") { Description = "Existing remote avatar path (under avatar/)." };
        private readonly Option<string?> _avatarFile = new("--avatar-file") { Description = "Local avatar image file to upload." };
        private readonly Option<string?> _creationTime = new("--creation-time") { Description = "Updated creation time (ISO 8601 UTC)." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _userName, _displayName, _email, _password, _jobLevel, _title, _legalName, _phone,
            _baseSalary, _bankAccount, _bankName, _bankAccountName, _managerId, _clearManager,
            _signingEntityId, _clearSigningEntity, _avatarPath, _avatarFile, _creationTime
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id)!;
            var existing = (await client.GetUserAsync(id)).User;

            var avatarPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client,
                purpose: "avatar",
                localFilePath: context.GetValue(_avatarFile),
                explicitRemotePath: context.GetValue(_avatarPath),
                currentRemotePath: existing.AvatarRelativePath);

            var clearManager = context.GetValue(_clearManager);
            var clearSigningEntity = context.GetValue(_clearSigningEntity);

            var request = new UpdateUserRequest
            {
                UserName = context.GetValue(_userName) ?? existing.UserName,
                DisplayName = context.GetValue(_displayName) ?? existing.DisplayName,
                Email = context.GetValue(_email) ?? existing.Email ?? string.Empty,
                Password = context.GetValue(_password),
                AvatarRelativePath = avatarPath,
                CreationTime = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_creationTime), "--creation-time") ?? existing.CreationTime,
                JobLevel = context.GetValue(_jobLevel) ?? existing.JobLevel,
                Title = context.GetValue(_title) ?? existing.Title,
                LegalName = context.GetValue(_legalName) ?? existing.LegalName,
                PhoneNumber = context.GetValue(_phone) ?? existing.PhoneNumber,
                BaseSalary = context.GetValue(_baseSalary) ?? existing.BaseSalary ?? 0m,
                BankAccount = context.GetValue(_bankAccount) ?? existing.BankAccount,
                BankName = context.GetValue(_bankName) ?? existing.BankName,
                BankAccountName = context.GetValue(_bankAccountName) ?? existing.BankAccountName,
                ManagerId = clearManager ? null : (context.GetValue(_managerId) ?? existing.ManagerId),
                SigningEntityId = clearSigningEntity ? null : (context.GetValue(_signingEntityId) ?? existing.SigningEntityId)
            };

            return await client.UpdateUserAsync(id, request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (UserDetailResponse)result;
            output.WriteLine(response.Message ?? "User updated.");
            WriteUserDetail(output, response.User);
        }
    }

    private sealed class SetRolesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "set-roles";
        protected override string Description => "Replace all assigned roles for a user (requires CanAssignRoleToUser).";

        private readonly Option<string> _id = new("--id") { Description = "User ID.", Required = true };
        private readonly Option<string[]?> _roles = new("--role")
        {
            Description = "Role name(s) to assign (repeatable or comma-separated; omit to clear all roles).",
            AllowMultipleArgumentsPerToken = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_id, _roles];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id)!;
            var roles = SplitValues(context.GetValue(_roles));
            return await client.UpdateUserRolesAsync(id, roles);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (UserDetailResponse)result;
            output.WriteLine(response.Message ?? "User roles updated.");
            output.WriteLine($"Roles: {(response.User.Roles.Count == 0 ? "(none)" : string.Join(", ", response.User.Roles))}");
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete an employee account (requires CanDeleteUsers).";

        private readonly Option<string> _id = new("--id") { Description = "User ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteUserAsync(context.GetValue(_id)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "User deleted.");
    }

    private sealed class UpdateProfileHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update-profile";
        protected override string Description => "Update your own profile details (display name, phone, legal name, bank info, avatar).";

        private readonly Option<string?> _displayName = new("--display-name") { Description = "Updated display name (if permitted by server settings)." };
        private readonly Option<string?> _legalName = new("--legal-name") { Description = "Updated legal name." };
        private readonly Option<string?> _phone = new("--phone") { Description = "Updated phone number." };
        private readonly Option<string?> _bankAccount = new("--bank-account") { Description = "Updated bank account number." };
        private readonly Option<string?> _bankName = new("--bank-name") { Description = "Updated bank name." };
        private readonly Option<string?> _bankAccountName = new("--bank-account-name") { Description = "Updated bank account holder name." };
        private readonly Option<string?> _avatarPath = new("--avatar-path") { Description = "Existing remote avatar path (under avatar/)." };
        private readonly Option<string?> _avatarFile = new("--avatar-file") { Description = "Local avatar image file to upload." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _displayName, _legalName, _phone, _bankAccount, _bankName, _bankAccountName, _avatarPath, _avatarFile
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var avatarPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client,
                purpose: "avatar",
                localFilePath: context.GetValue(_avatarFile),
                explicitRemotePath: context.GetValue(_avatarPath));

            var request = new UpdateMyProfileRequest
            {
                DisplayName = context.GetValue(_displayName),
                LegalName = context.GetValue(_legalName),
                PhoneNumber = context.GetValue(_phone),
                BankAccount = context.GetValue(_bankAccount),
                BankName = context.GetValue(_bankName),
                BankAccountName = context.GetValue(_bankAccountName),
                AvatarRelativePath = avatarPath
            };

            return await client.UpdateMyProfileAsync(request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (UserDetailResponse)result;
            output.WriteLine(response.Message ?? "Profile updated.");
            WriteUserDetail(output, response.User);
        }
    }

    private sealed class ReportLineHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "report-line";
        protected override string Description => "View reporting chain, direct reports, and peers (self or requires CanViewReportLine).";

        private readonly Option<string?> _userId = new("--user-id") { Description = "Target user ID (defaults to current user)." };

        protected override IEnumerable<Option> CommandOptions() => [_userId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetReportLineAsync(context.GetValue(_userId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ReportLineResponse)result;
            output.WriteLine($"Target: {response.TargetUser.DisplayName} (@{response.TargetUser.UserName}) [{response.TargetUser.Id}]");
            if (!string.IsNullOrWhiteSpace(response.Warning))
            {
                output.WriteLine($"Warning: {response.Warning}");
            }

            output.WriteLine($"Managers ({CliParsingHelper.FmtInt(response.ManagerChain.Count)}):");
            foreach (var manager in response.ManagerChain)
            {
                output.WriteLine($"  ^ {manager.DisplayName} (@{manager.UserName}) [{manager.Id}]");
            }

            output.WriteLine($"Direct Reports ({CliParsingHelper.FmtInt(response.Subordinates.Count)}):");
            foreach (var sub in response.Subordinates)
            {
                output.WriteLine($"  v {sub.DisplayName} (@{sub.UserName}) [{sub.Id}]");
            }

            output.WriteLine($"Peers ({CliParsingHelper.FmtInt(response.Peers.Count)}):");
            foreach (var peer in response.Peers)
            {
                output.WriteLine($"  - {peer.DisplayName} (@{peer.UserName}) [{peer.Id}]");
            }
        }
    }

    private sealed class PromotionsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "promotions";
        protected override string Description => "List promotion history records.";

        private readonly Option<int> _take = new("--take") { Description = "Maximum rows to return (1..500, default 100).", DefaultValueFactory = _ => 100 };

        protected override IEnumerable<Option> CommandOptions() => [_take];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListPromotionsAsync(context.GetValue(_take));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListPromotionsResponse)result;
            output.WriteLine(
                $"Promotions this year: {CliParsingHelper.FmtInt(response.TotalPromotionsThisYear)} | My promotions: {CliParsingHelper.FmtInt(response.MyPromotionCount)}");
            foreach (var item in response.Histories)
            {
                output.WriteLine(
                    $"#{CliParsingHelper.FmtInt(item.Id)}  {CliParsingHelper.FmtDate(item.ChangeTime)} | {item.UserDisplayName} (@{item.UserName}) | {item.OldJobLevel ?? "-"} -> {item.NewJobLevel ?? "-"} | {item.OldTitle ?? "-"} -> {item.NewTitle ?? "-"}");
            }
        }
    }

    private sealed class PromoteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "promote";
        protected override string Description => "Record a promotion and update a user's job level and title (requires CanEditAndViewDetailsOfUsers).";

        private readonly Option<string> _userId = new("--user-id") { Description = "Employee user ID.", Required = true };
        private readonly Option<string> _jobLevel = new("--job-level") { Description = "New job level.", Required = true };
        private readonly Option<string> _title = new("--title") { Description = "New job title.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_userId, _jobLevel, _title];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreatePromotionAsync(new CreatePromotionRequest
            {
                UserId = context.GetValue(_userId)!,
                NewJobLevel = context.GetValue(_jobLevel)!,
                NewTitle = context.GetValue(_title)!
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (PromotionResponse)result;
            var p = response.Promotion;
            output.WriteLine(response.Message ?? "Promotion recorded.");
            output.WriteLine(
                $"#{CliParsingHelper.FmtInt(p.Id)} {p.UserDisplayName}: {p.OldJobLevel ?? "-"} / {p.OldTitle ?? "-"} -> {p.NewJobLevel} / {p.NewTitle}");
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

    private static void WriteSummaryLine(TextWriter output, UserSummaryDto user)
    {
        var rolePart = user.Roles.Count > 0 ? $" | Roles: {string.Join(", ", user.Roles)}" : string.Empty;
        var titlePart = !string.IsNullOrWhiteSpace(user.Title) || !string.IsNullOrWhiteSpace(user.JobLevel)
            ? $" | {user.JobLevel ?? "-"} {user.Title ?? string.Empty}".TrimEnd()
            : string.Empty;
        output.WriteLine($"{user.Id}  {user.DisplayName} (@{user.UserName}){titlePart}{rolePart}");
    }

    private static void WriteUserDetail(TextWriter output, UserDetailDto user)
    {
        output.WriteLine($"ID:             {user.Id}");
        output.WriteLine($"Username:       {user.UserName}");
        output.WriteLine($"Display Name:   {user.DisplayName}");
        output.WriteLine($"Email:          {user.Email ?? "(none)"}");
        output.WriteLine($"Job Level:      {user.JobLevel ?? "(none)"}");
        output.WriteLine($"Title:          {user.Title ?? "(none)"}");
        output.WriteLine($"Manager:        {(user.ManagerId == null ? "(none)" : $"{user.ManagerDisplayName} [{user.ManagerId}]")}");
        output.WriteLine($"Signing Entity: {(user.SigningEntityId == null ? "(none)" : $"{user.SigningEntityName} [#{CliParsingHelper.FmtInt(user.SigningEntityId.Value)}]")}");
        output.WriteLine($"Roles:          {(user.Roles.Count == 0 ? "(none)" : string.Join(", ", user.Roles))}");
        if (user.BaseSalary.HasValue)
        {
            output.WriteLine($"Base Salary:    {CliParsingHelper.FmtDecimal(user.BaseSalary.Value)}");
        }

        if (!string.IsNullOrWhiteSpace(user.BankName) || !string.IsNullOrWhiteSpace(user.BankAccount))
        {
            output.WriteLine($"Bank:           {user.BankName ?? "-"} / {user.BankAccount ?? "-"} ({user.BankAccountName ?? "-"})");
        }
    }
}
