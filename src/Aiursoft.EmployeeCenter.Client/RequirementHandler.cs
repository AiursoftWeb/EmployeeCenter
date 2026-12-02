using System.CommandLine;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class RequirementHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "requirement";
    protected override string Description => "Submit, review, comment on, and approve project requirements.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new ApproveHandler(env),
        new RejectHandler(env),
        new RequestChangesHandler(env),
        new CommentHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List requirements (scope: approved, mine, history, pending).";

        private readonly Option<string> _scope = new("--scope") { Description = "Scope: approved, mine, history, pending (default: approved).", DefaultValueFactory = _ => "approved" };
        protected override IEnumerable<Option> CommandOptions() => [_scope];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListRequirementsAsync(context.GetValue(_scope) ?? "approved");

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (RequirementListResponse)result;
            output.WriteLine($"Requirements ({CliParsingHelper.FmtInt(r.Requirements.Count)}):");
            if (r.Requirements.Count == 0)
            {
                output.WriteLine("  (none)");
                return;
            }

            foreach (var item in r.Requirements)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(item.Id)} [{item.Status}] {item.Title} | Submitter: {item.SubmitterDisplayName ?? item.SubmitterId}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full requirement content and comment tree.";

        private readonly Option<int> _id = new("--id") { Description = "Requirement ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetRequirementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((RequirementDetailResponse)result).Requirement);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Submit a new project requirement.";

        private readonly Option<string> _title = new("--title") { Description = "Requirement title.", Required = true };
        private readonly Option<string?> _content = new("--content") { Description = "Markdown content." };
        private readonly Option<string?> _contentFile = new("--content-file") { Description = "Read content from local file." };
        protected override IEnumerable<Option> CommandOptions() => [_title, _content, _contentFile];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var body = await ResolveContentAsync(context.GetValue(_content), context.GetValue(_contentFile));
            return await client.CreateRequirementAsync(new SaveRequirementRequest
            {
                Title = context.GetValue(_title)!,
                Content = body
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((RequirementDetailResponse)result).Requirement);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a requirement.";

        private readonly Option<int> _id = new("--id") { Description = "Requirement ID.", Required = true };
        private readonly Option<string?> _title = new("--title") { Description = "Requirement title." };
        private readonly Option<string?> _content = new("--content") { Description = "Markdown content." };
        private readonly Option<string?> _contentFile = new("--content-file") { Description = "Read content from local file." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _title, _content, _contentFile];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetRequirementAsync(id)).Requirement;
            var rawContent = context.GetValue(_content);
            var contentFile = context.GetValue(_contentFile);
            var body = rawContent != null || contentFile != null
                ? await ResolveContentAsync(rawContent, contentFile)
                : existing.Content;

            return await client.UpdateRequirementAsync(id, new SaveRequirementRequest
            {
                Title = context.GetValue(_title) ?? existing.Title,
                Content = body
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((RequirementDetailResponse)result).Requirement);
    }

    private sealed class ApproveHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "approve";
        protected override string Description => "Approve a requirement (requires CanApproveProjectRequirements).";

        private readonly Option<int> _id = new("--id") { Description = "Requirement ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ApproveRequirementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((RequirementDetailResponse)result).Requirement);
    }

    private sealed class RejectHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "reject";
        protected override string Description => "Reject a requirement (requires CanApproveProjectRequirements).";

        private readonly Option<int> _id = new("--id") { Description = "Requirement ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RejectRequirementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((RequirementDetailResponse)result).Requirement);
    }

    private sealed class RequestChangesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "request-changes";
        protected override string Description => "Request changes on a requirement (requires CanApproveProjectRequirements).";

        private readonly Option<int> _id = new("--id") { Description = "Requirement ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RequestChangesRequirementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((RequirementDetailResponse)result).Requirement);
    }

    private sealed class CommentHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "comment";
        protected override string Description => "Add a comment or reply to a requirement.";

        private readonly Option<int> _id = new("--id") { Description = "Requirement ID.", Required = true };
        private readonly Option<string> _content = new("--content") { Description = "Comment content.", Required = true };
        private readonly Option<int?> _replyTo = new("--reply-to") { Description = "Optional parent comment ID." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _content, _replyTo];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.AddRequirementCommentAsync(context.GetValue(_id), new AddRequirementCommentRequest
            {
                Content = context.GetValue(_content)!,
                ReplyToId = context.GetValue(_replyTo)
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var c = ((RequirementCommentResponse)result).Comment;
            output.WriteLine($"Comment #{CliParsingHelper.FmtInt(c.Id)} posted by {c.AuthorDisplayName ?? c.AuthorId}: {c.Content}");
        }
    }

    private static async Task<string> ResolveContentAsync(string? inlineContent, string? filePath)
    {
        if (!string.IsNullOrWhiteSpace(inlineContent) && !string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Specify either --content or --content-file, not both.");
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath)) throw new ArgumentException($"Content file not found: {filePath}");
            return await File.ReadAllTextAsync(filePath);
        }
        if (string.IsNullOrWhiteSpace(inlineContent))
            throw new ArgumentException("Either --content or --content-file is required.");
        return inlineContent;
    }

    private static void WriteDetail(TextWriter output, RequirementDetailDto r)
    {
        output.WriteLine($"Requirement #{CliParsingHelper.FmtInt(r.Id)} [{r.Status}]: {r.Title}");
        output.WriteLine($"  Submitter: {r.SubmitterDisplayName ?? r.SubmitterId} | Updated: {CliParsingHelper.FmtDateTime(r.UpdateTime)} UTC");
        output.WriteLine(r.Content);
        if (r.Comments.Count > 0)
        {
            output.WriteLine($"Comments ({CliParsingHelper.FmtInt(r.Comments.Count)} top-level):");
            foreach (var c in r.Comments)
            {
                WriteCommentTree(output, c, 1);
            }
        }
    }

    private static void WriteCommentTree(TextWriter output, RequirementCommentDto c, int depth)
    {
        var indent = new string(' ', depth * 2);
        output.WriteLine($"{indent}- #{CliParsingHelper.FmtInt(c.Id)} {c.AuthorDisplayName ?? c.AuthorId}: {c.Content}");
        foreach (var reply in c.Replies)
        {
            WriteCommentTree(output, reply, depth + 1);
        }
    }
}
