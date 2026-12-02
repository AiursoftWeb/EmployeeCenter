using System.CommandLine;
using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class WeeklyReportHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "report";
    protected override string Description => "Submit, browse, edit, and delete weekly reports and manage your personal notepad.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new AvailableWeeksHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env),
        new NotepadGetHandler(env),
        new NotepadSetHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List weekly reports with optional user and pagination filters.";

        private readonly Option<string?> _userId = new("--user-id") { Description = "Filter by user ID." };
        private readonly Option<int> _take = new("--take") { Description = "Maximum reports to return (1..100, default 20).", DefaultValueFactory = _ => 20 };
        private readonly Option<string?> _beforeWeek = new("--before-week") { Description = "Cursor: WeekStartDate (ISO 8601)." };
        private readonly Option<string?> _beforeCreate = new("--before-create") { Description = "Cursor: CreateTime (ISO 8601)." };

        protected override IEnumerable<Option> CommandOptions() => [_userId, _take, _beforeWeek, _beforeCreate];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListWeeklyReportsAsync(
                context.GetValue(_userId),
                context.GetValue(_take),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_beforeWeek), "--before-week"),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_beforeCreate), "--before-create"));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListWeeklyReportsResponse)result;
            output.WriteLine(
                $"Current week submitted: {response.CurrentWeekSubmitted} | Missing recent weeks: {CliParsingHelper.FmtInt(response.MissingWeeksCount)} | Force project association: {response.ForceProjectAssociation}");
            if (response.Reports.Count == 0)
            {
                output.WriteLine("No weekly reports found.");
                return;
            }

            foreach (var report in response.Reports)
            {
                WriteReportLine(output, report);
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full content and project hours for a weekly report.";

        private readonly Option<int> _id = new("--id") { Description = "Weekly report ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetWeeklyReportAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteReportDetail(output, ((WeeklyReportResponse)result).Report);
    }

    private sealed class AvailableWeeksHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "available-weeks";
        protected override string Description => "List available Sunday-aligned weeks for submitting weekly reports.";

        private readonly Option<string?> _userId = new("--user-id") { Description = "Optional target user ID (requires CanManageAnyoneWeeklyReport)." };

        protected override IEnumerable<Option> CommandOptions() => [_userId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetAvailableWeeklyReportWeeksAsync(context.GetValue(_userId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (AvailableWeeksResponse)result;
            output.WriteLine($"Available weeks for {response.UserId} ({CliParsingHelper.FmtInt(response.Weeks.Count)}):");
            foreach (var week in response.Weeks)
            {
                var status = week.AlreadySubmitted ? "submitted" : "open";
                output.WriteLine(
                    $"  {CliParsingHelper.FmtDate(week.WeekStartDate)} .. {CliParsingHelper.FmtDate(week.WeekEndDate)} [{status}]");
            }
        }
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create (or append to an existing same-week) weekly report.";

        private readonly Option<string?> _content = new("--content") { Description = "Report markdown content." };
        private readonly Option<string?> _contentFile = new("--content-file") { Description = "Read report content from a local file." };
        private readonly Option<string?> _week = new("--week") { Description = "Optional week date (YYYY-MM-DD; aligned to Sunday, defaults to current week)." };
        private readonly Option<string?> _onBehalfOf = new("--on-behalf-of") { Description = "Optional target user ID (requires CanManageAnyoneWeeklyReport)." };
        private readonly Option<string[]?> _reqs = new("--req")
        {
            Description = "Project requirement hours in REQUIREMENT_ID:HOURS format (repeatable).",
            AllowMultipleArgumentsPerToken = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_content, _contentFile, _week, _onBehalfOf, _reqs];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var content = await ResolveContentAsync(context.GetValue(_content), context.GetValue(_contentFile), allowEmpty: false);
            var requirements = ParseRequirements(context.GetValue(_reqs));

            return await client.CreateWeeklyReportAsync(new CreateWeeklyReportRequest
            {
                Content = content,
                WeekStartDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_week), "--week"),
                OnBehalfOfUserId = context.GetValue(_onBehalfOf),
                Requirements = requirements
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (WeeklyReportResponse)result;
            output.WriteLine(response.Message ?? "Weekly report saved.");
            WriteReportDetail(output, response.Report);
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Edit an existing weekly report (own within 28 days, or any with CanManageAnyoneWeeklyReport).";

        private readonly Option<int> _id = new("--id") { Description = "Weekly report ID.", Required = true };
        private readonly Option<string?> _content = new("--content") { Description = "Updated report markdown content." };
        private readonly Option<string?> _contentFile = new("--content-file") { Description = "Read updated report content from a local file." };
        private readonly Option<string[]?> _reqs = new("--req")
        {
            Description = "Replacement requirement hours in REQUIREMENT_ID:HOURS format (repeatable).",
            AllowMultipleArgumentsPerToken = true
        };
        private readonly Option<bool> _clearReqs = new("--clear-reqs") { Description = "Clear all requirement hour associations." };

        protected override IEnumerable<Option> CommandOptions() => [_id, _content, _contentFile, _reqs, _clearReqs];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetWeeklyReportAsync(id)).Report;

            var rawContent = context.GetValue(_content);
            var rawFile = context.GetValue(_contentFile);
            var content = string.IsNullOrWhiteSpace(rawContent) && string.IsNullOrWhiteSpace(rawFile)
                ? existing.Content
                : await ResolveContentAsync(rawContent, rawFile, allowEmpty: false);

            var rawReqs = context.GetValue(_reqs);
            var clearReqs = context.GetValue(_clearReqs);
            if (clearReqs && rawReqs is { Length: > 0 })
            {
                throw new ArgumentException("Cannot use --clear-reqs together with --req.");
            }

            List<WeeklyReportRequirementInput> requirements;
            if (clearReqs)
            {
                requirements = [];
            }
            else if (rawReqs is { Length: > 0 })
            {
                requirements = ParseRequirements(rawReqs);
            }
            else
            {
                requirements = existing.Requirements
                    .Select(r => new WeeklyReportRequirementInput
                    {
                        RequirementId = r.RequirementId,
                        Hours = r.Hours
                    })
                    .ToList();
            }

            return await client.UpdateWeeklyReportAsync(id, new UpdateWeeklyReportRequest
            {
                Content = content,
                Requirements = requirements
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (WeeklyReportResponse)result;
            output.WriteLine(response.Message ?? "Weekly report updated.");
            WriteReportDetail(output, response.Report);
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a weekly report (own or with CanManageAnyoneWeeklyReport).";

        private readonly Option<int> _id = new("--id") { Description = "Weekly report ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteWeeklyReportAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Weekly report deleted.");
    }

    private sealed class NotepadGetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "notepad-get";
        protected override string Description => "Read your personal weekly-report scratchpad.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetNotepadAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (NotepadResponse)result;
            if (response.UpdateTime.HasValue)
            {
                output.WriteLine($"Last updated: {CliParsingHelper.FmtDateTime(response.UpdateTime.Value)}");
            }

            output.WriteLine(response.Content);
        }
    }

    private sealed class NotepadSetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "notepad-set";
        protected override string Description => "Save your personal weekly-report scratchpad.";

        private readonly Option<string?> _content = new("--content") { Description = "Notepad content." };
        private readonly Option<string?> _contentFile = new("--content-file") { Description = "Read notepad content from a local file." };
        private readonly Option<bool> _clear = new("--clear") { Description = "Clear notepad content to empty." };

        protected override IEnumerable<Option> CommandOptions() => [_content, _contentFile, _clear];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var clear = context.GetValue(_clear);
            var rawContent = context.GetValue(_content);
            var rawFile = context.GetValue(_contentFile);

            if (clear && (!string.IsNullOrWhiteSpace(rawContent) || !string.IsNullOrWhiteSpace(rawFile)))
            {
                throw new ArgumentException("Cannot use --clear together with --content or --content-file.");
            }

            var content = clear
                ? string.Empty
                : await ResolveContentAsync(rawContent, rawFile, allowEmpty: true);

            return await client.SaveNotepadAsync(content);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (NotepadResponse)result;
            output.WriteLine(response.Message ?? "Personal notepad saved.");
        }
    }

    private static async Task<string> ResolveContentAsync(string? inlineContent, string? filePath, bool allowEmpty)
    {
        if (!string.IsNullOrWhiteSpace(inlineContent) && !string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Specify either --content or --content-file, not both.");
        }

        string resolved;
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath))
            {
                throw new ArgumentException($"Content file does not exist: {filePath}");
            }

            resolved = await File.ReadAllTextAsync(filePath);
        }
        else
        {
            resolved = inlineContent ?? string.Empty;
        }

        if (!allowEmpty && string.IsNullOrWhiteSpace(resolved))
        {
            throw new ArgumentException("Specify --content or --content-file with non-empty text.");
        }

        return resolved;
    }

    private static List<WeeklyReportRequirementInput> ParseRequirements(string[]? rawEntries)
    {
        if (rawEntries == null || rawEntries.Length == 0)
        {
            return [];
        }

        var list = new List<WeeklyReportRequirementInput>();
        foreach (var raw in rawEntries.SelectMany(e => e.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var parts = raw.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var reqId) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) ||
                hours is < 1 or > 168)
            {
                throw new ArgumentException($"Invalid --req value '{raw}'. Expected REQUIREMENT_ID:HOURS (1..168), e.g. 12:8.");
            }

            list.Add(new WeeklyReportRequirementInput
            {
                RequirementId = reqId,
                Hours = hours
            });
        }

        return list;
    }

    private static void WriteReportLine(TextWriter output, WeeklyReportDto report)
    {
        var firstLine = report.Content
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? string.Empty;
        if (firstLine.Length > 80)
        {
            firstLine = firstLine[..80] + "...";
        }

        output.WriteLine(
            $"#{CliParsingHelper.FmtInt(report.Id)}  {CliParsingHelper.FmtDate(report.WeekStartDate)}..{CliParsingHelper.FmtDate(report.WeekEndDate)} | {report.UserDisplayName ?? report.UserId} | {firstLine}");
    }

    private static void WriteReportDetail(TextWriter output, WeeklyReportDto report)
    {
        output.WriteLine($"ID:      #{CliParsingHelper.FmtInt(report.Id)}");
        output.WriteLine($"Author:  {report.UserDisplayName ?? report.UserId} (@{report.UserName ?? "-"})");
        output.WriteLine($"Week:    {CliParsingHelper.FmtDate(report.WeekStartDate)} .. {CliParsingHelper.FmtDate(report.WeekEndDate)}");
        output.WriteLine($"Created: {CliParsingHelper.FmtDateTime(report.CreateTime)}");
        if (report.Requirements.Count > 0)
        {
            output.WriteLine("Projects:");
            foreach (var req in report.Requirements)
            {
                output.WriteLine($"  - #{CliParsingHelper.FmtInt(req.RequirementId)} {req.RequirementTitle ?? "(requirement)"}: {CliParsingHelper.FmtInt(req.Hours)}h");
            }
        }

        output.WriteLine("---");
        output.WriteLine(report.Content);
    }
}
