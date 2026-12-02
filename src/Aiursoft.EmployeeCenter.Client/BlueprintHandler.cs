using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class BlueprintHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "blueprint";
    protected override string Description => "Manage technical blueprints and blueprint folders.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env),
        new FolderListHandler(env),
        new FolderCreateHandler(env),
        new FolderUpdateHandler(env),
        new FolderDeleteHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List blueprints and subfolders in root or a given folder.";

        private readonly Option<int?> _folderId = new("--folder-id") { Description = "Optional folder ID." };
        protected override IEnumerable<Option> CommandOptions() => [_folderId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListBlueprintsAsync(context.GetValue(_folderId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (BlueprintListResponse)result;
            output.WriteLine($"Folder: {(r.CurrentFolder == null ? "(root)" : $"#{CliParsingHelper.FmtInt(r.CurrentFolder.Id)} {r.CurrentFolder.Name}")}");
            output.WriteLine($"Subfolders ({CliParsingHelper.FmtInt(r.SubFolders.Count)}):");
            foreach (var f in r.SubFolders)
            {
                output.WriteLine($"  [DIR] #{CliParsingHelper.FmtInt(f.Id)} {f.Name}");
            }
            output.WriteLine($"Blueprints ({CliParsingHelper.FmtInt(r.Blueprints.Count)}):");
            foreach (var b in r.Blueprints)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(b.Id)} {b.Title} | Author: {b.AuthorDisplayName ?? b.AuthorId} | Updated: {CliParsingHelper.FmtDateTime(b.UpdateTime)}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Read a blueprint's full Markdown content.";

        private readonly Option<int> _id = new("--id") { Description = "Blueprint ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetBlueprintAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((BlueprintDetailResponse)result).Blueprint);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a blueprint (requires CanManageBlueprints).";

        private readonly Option<string> _title = new("--title") { Description = "Blueprint title.", Required = true };
        private readonly Option<string?> _content = new("--content") { Description = "Markdown content." };
        private readonly Option<string?> _contentFile = new("--content-file") { Description = "Read Markdown content from a local file." };
        private readonly Option<int?> _folderId = new("--folder-id") { Description = "Optional folder ID." };
        protected override IEnumerable<Option> CommandOptions() => [_title, _content, _contentFile, _folderId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var body = await ResolveContentAsync(context.GetValue(_content), context.GetValue(_contentFile));
            return await client.CreateBlueprintAsync(new SaveBlueprintRequest
            {
                Title = context.GetValue(_title)!,
                Content = body,
                FolderId = context.GetValue(_folderId)
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((BlueprintDetailResponse)result).Blueprint);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a blueprint.";

        private readonly Option<int> _id = new("--id") { Description = "Blueprint ID.", Required = true };
        private readonly Option<string?> _title = new("--title") { Description = "Blueprint title." };
        private readonly Option<string?> _content = new("--content") { Description = "Markdown content." };
        private readonly Option<string?> _contentFile = new("--content-file") { Description = "Read Markdown content from a local file." };
        private readonly Option<int?> _folderId = new("--folder-id") { Description = "Target folder ID." };
        private readonly Option<bool> _toRoot = new("--to-root") { Description = "Move blueprint to root folder." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _title, _content, _contentFile, _folderId, _toRoot];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetBlueprintAsync(id)).Blueprint;
            var rawContent = context.GetValue(_content);
            var contentFile = context.GetValue(_contentFile);
            var body = rawContent != null || contentFile != null
                ? await ResolveContentAsync(rawContent, contentFile)
                : existing.Content;

            return await client.UpdateBlueprintAsync(id, new SaveBlueprintRequest
            {
                Title = context.GetValue(_title) ?? existing.Title,
                Content = body,
                FolderId = context.GetValue(_toRoot) ? null : context.GetValue(_folderId) ?? existing.FolderId
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((BlueprintDetailResponse)result).Blueprint);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a blueprint.";

        private readonly Option<int> _id = new("--id") { Description = "Blueprint ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteBlueprintAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Blueprint deleted.");
    }

    private sealed class FolderListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "folder-list";
        protected override string Description => "List all blueprint folders.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListBlueprintFoldersAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (BlueprintFolderListResponse)result;
            output.WriteLine($"Blueprint Folders ({CliParsingHelper.FmtInt(r.Folders.Count)}):");
            foreach (var f in r.Folders)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(f.Id)} {f.Name} (Parent: {(f.ParentFolderId.HasValue ? "#" + CliParsingHelper.FmtInt(f.ParentFolderId.Value) : "root")})");
            }
        }
    }

    private sealed class FolderCreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "folder-create";
        protected override string Description => "Create a blueprint folder.";

        private readonly Option<string> _name = new("--name") { Description = "Folder name.", Required = true };
        private readonly Option<int?> _parentId = new("--parent-id") { Description = "Parent folder ID." };
        protected override IEnumerable<Option> CommandOptions() => [_name, _parentId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateBlueprintFolderAsync(new SaveBlueprintFolderRequest
            {
                Name = context.GetValue(_name)!,
                ParentFolderId = context.GetValue(_parentId)
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var f = ((BlueprintFolderDetailResponse)result).Folder;
            output.WriteLine($"Blueprint Folder #{CliParsingHelper.FmtInt(f.Id)}: {f.Name}");
        }
    }

    private sealed class FolderUpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "folder-update";
        protected override string Description => "Rename or move a blueprint folder.";

        private readonly Option<int> _id = new("--id") { Description = "Folder ID.", Required = true };
        private readonly Option<string> _name = new("--name") { Description = "Folder name.", Required = true };
        private readonly Option<int?> _parentId = new("--parent-id") { Description = "Parent folder ID (omit for root)." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _name, _parentId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.UpdateBlueprintFolderAsync(context.GetValue(_id), new SaveBlueprintFolderRequest
            {
                Name = context.GetValue(_name)!,
                ParentFolderId = context.GetValue(_parentId)
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var f = ((BlueprintFolderDetailResponse)result).Folder;
            output.WriteLine($"Blueprint Folder #{CliParsingHelper.FmtInt(f.Id)} updated: {f.Name}");
        }
    }

    private sealed class FolderDeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "folder-delete";
        protected override string Description => "Delete an empty blueprint folder.";

        private readonly Option<int> _id = new("--id") { Description = "Folder ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteBlueprintFolderAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Blueprint folder deleted.");
    }

    private static async Task<string> ResolveContentAsync(string? inlineContent, string? filePath)
    {
        if (!string.IsNullOrWhiteSpace(inlineContent) && !string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Specify either --content or --content-file, not both.");
        }

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath)) throw new ArgumentException($"Content file not found: {filePath}");
            return await File.ReadAllTextAsync(filePath);
        }

        if (string.IsNullOrWhiteSpace(inlineContent))
        {
            throw new ArgumentException("Either --content or --content-file is required.");
        }

        return inlineContent;
    }

    private static void WriteDetail(TextWriter output, BlueprintDetailDto b)
    {
        output.WriteLine($"Blueprint #{CliParsingHelper.FmtInt(b.Id)}: {b.Title}");
        output.WriteLine($"  Folder: {b.FolderName ?? "(root)"} | Author: {b.AuthorDisplayName ?? b.AuthorId} | Updated: {CliParsingHelper.FmtDateTime(b.UpdateTime)} UTC");
        output.WriteLine(b.Content);
    }
}
