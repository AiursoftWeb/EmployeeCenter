using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class ContractHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "contract";
    protected override string Description => "Manage contracts, contract folders, OCR results, and contract audit logs.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new MoveHandler(env),
        new DeleteHandler(env),
        new OcrHandler(env),
        new ResetOcrHandler(env),
        new HistoryHandler(env),
        new FolderHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List sub-folders and contracts inside a folder (defaults to root).";

        private readonly Option<int?> _folderId = new("--folder-id") { Description = "Folder ID (omit for root)." };

        protected override IEnumerable<Option> CommandOptions() => [_folderId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListContractsAsync(context.GetValue(_folderId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListContractsResponse)result;
            var location = response.CurrentFolderId.HasValue
                ? $"#{CliParsingHelper.FmtInt(response.CurrentFolderId.Value)} {response.CurrentFolderName}"
                : "(root)";
            output.WriteLine($"Folder: {location}");

            if (response.SubFolders.Count > 0)
            {
                output.WriteLine($"== Folders ({CliParsingHelper.FmtInt(response.SubFolders.Count)}) ==");
                foreach (var folder in response.SubFolders)
                {
                    WriteFolderLine(output, folder);
                }
            }

            output.WriteLine($"== Contracts ({CliParsingHelper.FmtInt(response.Contracts.Count)}) ==");
            foreach (var contract in response.Contracts)
            {
                WriteContractLine(output, contract);
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of a contract.";

        private readonly Option<int> _id = new("--id") { Description = "Contract ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetContractAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteContractDetail(output, ((ContractResponse)result).Contract);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a contract record (uploads local --file or references remote --file-path; requires CanCreateContract).";

        private readonly Option<string> _name = new("--name") { Description = "Contract display name.", Required = true };
        private readonly Option<string?> _file = new("--file") { Description = "Local contract file to upload to Vault (purpose: contract)." };
        private readonly Option<string?> _filePath = new("--file-path") { Description = "Existing remote Vault file path (under contract/)." };
        private readonly Option<string> _status = new("--status")
        {
            Description = "Contract status: PendingSignature, Active, or Invalid (default Active).",
            DefaultValueFactory = _ => "Active"
        };
        private readonly Option<bool> _isPublic = new("--public") { Description = "Mark the contract as visible to all authenticated employees." };
        private readonly Option<int?> _folderId = new("--folder-id") { Description = "Optional parent folder ID." };

        protected override IEnumerable<Option> CommandOptions() => [_name, _file, _filePath, _status, _isPublic, _folderId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var resolvedPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client,
                purpose: "contract",
                localFilePath: context.GetValue(_file),
                explicitRemotePath: context.GetValue(_filePath));

            if (string.IsNullOrWhiteSpace(resolvedPath))
            {
                throw new ArgumentException("Specify either --file (local upload) or --file-path (existing remote contract/ path).");
            }

            return await client.CreateContractAsync(new SaveContractRequest
            {
                Name = context.GetValue(_name)!,
                FilePath = resolvedPath,
                Status = context.GetValue(_status)!,
                IsPublic = context.GetValue(_isPublic),
                FolderId = context.GetValue(_folderId)
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ContractResponse)result;
            output.WriteLine(response.Message ?? "Contract created.");
            WriteContractDetail(output, response.Contract);
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a contract's metadata or replace its file (requires CanCreateContract).";

        private readonly Option<int> _id = new("--id") { Description = "Contract ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Updated contract name." };
        private readonly Option<string?> _file = new("--file") { Description = "Replacement local contract file to upload." };
        private readonly Option<string?> _filePath = new("--file-path") { Description = "Replacement remote Vault path (under contract/)." };
        private readonly Option<string?> _status = new("--status") { Description = "Updated status: PendingSignature, Active, or Invalid." };
        private readonly Option<bool?> _isPublic = new("--public") { Description = "Set public visibility (true/false)." };
        private readonly Option<int?> _folderId = new("--folder-id") { Description = "Move to folder ID." };
        private readonly Option<bool> _root = new("--root") { Description = "Move contract to root folder." };

        protected override IEnumerable<Option> CommandOptions() => [_id, _name, _file, _filePath, _status, _isPublic, _folderId, _root];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetContractAsync(id)).Contract;

            var resolvedPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client,
                purpose: "contract",
                localFilePath: context.GetValue(_file),
                explicitRemotePath: context.GetValue(_filePath),
                currentRemotePath: existing.FilePath);

            var folderId = context.GetValue(_root)
                ? null
                : (context.GetValue(_folderId) ?? existing.FolderId);

            return await client.UpdateContractAsync(id, new SaveContractRequest
            {
                Name = context.GetValue(_name) ?? existing.Name,
                FilePath = resolvedPath!,
                Status = context.GetValue(_status) ?? existing.Status,
                IsPublic = context.GetValue(_isPublic) ?? existing.IsPublic,
                FolderId = folderId
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ContractResponse)result;
            output.WriteLine(response.Message ?? "Contract updated.");
            WriteContractDetail(output, response.Contract);
        }
    }

    private sealed class MoveHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "move";
        protected override string Description => "Move a contract to another folder or to root (requires CanCreateContract).";

        private readonly Option<int> _id = new("--id") { Description = "Contract ID.", Required = true };
        private readonly Option<int?> _folderId = new("--folder-id") { Description = "Destination folder ID (omit to move to root)." };

        protected override IEnumerable<Option> CommandOptions() => [_id, _folderId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.MoveContractAsync(context.GetValue(_id), context.GetValue(_folderId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ContractResponse)result;
            output.WriteLine(response.Message ?? "Contract moved.");
            WriteContractLine(output, response.Contract);
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a contract (requires CanCreateContract).";

        private readonly Option<int> _id = new("--id") { Description = "Contract ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteContractAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Contract deleted.");
    }

    private sealed class OcrHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "ocr";
        protected override string Description => "Inspect OCR processing status and extracted text for a contract.";

        private readonly Option<int> _id = new("--id") { Description = "Contract ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetContractOcrAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteOcrOutput(output, (ContractOcrResponse)result);
    }

    private sealed class ResetOcrHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "reset-ocr";
        protected override string Description => "Reset OCR counters/results and re-run OCR for a contract (requires CanCreateContract).";

        private readonly Option<int> _id = new("--id") { Description = "Contract ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ResetContractOcrAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ContractOcrResponse)result;
            output.WriteLine(response.Message ?? "OCR reset.");
            WriteOcrOutput(output, response);
        }
    }

    private sealed class HistoryHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "history";
        protected override string Description => "View contract audit logs (requires CanViewContractHistory).";

        private readonly Option<string?> _contractKey = new("--contract-key") { Description = "Filter by contract HistoryKey." };
        private readonly Option<int> _page = new("--page") { Description = "Page number (default 1).", DefaultValueFactory = _ => 1 };
        private readonly Option<int> _pageSize = new("--page-size") { Description = "Page size (1..100, default 25).", DefaultValueFactory = _ => 25 };

        protected override IEnumerable<Option> CommandOptions() => [_contractKey, _page, _pageSize];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetContractHistoryAsync(
                context.GetValue(_contractKey),
                context.GetValue(_page),
                context.GetValue(_pageSize));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ContractHistoryResponse)result;
            if (response.Logs.Count == 0)
            {
                output.WriteLine("No contract change logs found.");
                return;
            }

            foreach (var log in response.Logs)
            {
                output.WriteLine(
                    $"{CliParsingHelper.FmtDateTime(log.CreatedAt)} | [{log.Action}] {log.ContractName} ({log.ContractKey ?? "-"}) | by {log.UserName}");
            }
        }
    }

    private sealed class FolderHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "folder";
        protected override string Description => "List, create, rename/move, or delete contract folders.";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListFoldersHandler(env),
            new CreateFolderHandler(env),
            new UpdateFolderHandler(env),
            new DeleteFolderHandler(env)
        ];

        private sealed class ListFoldersHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List contract folders.";

            private readonly Option<int?> _parentId = new("--parent-id") { Description = "Parent folder ID (omit for root)." };
            private readonly Option<bool> _all = new("--all") { Description = "List all folders across all levels." };

            protected override IEnumerable<Option> CommandOptions() => [_parentId, _all];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListContractFoldersAsync(context.GetValue(_parentId), context.GetValue(_all));

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (ListContractFoldersResponse)result;
                if (response.Folders.Count == 0)
                {
                    output.WriteLine("No contract folders found.");
                    return;
                }

                foreach (var folder in response.Folders)
                {
                    WriteFolderLine(output, folder);
                }
            }
        }

        private sealed class CreateFolderHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create a contract folder (requires CanCreateContract).";

            private readonly Option<string> _name = new("--name") { Description = "Folder name.", Required = true };
            private readonly Option<int?> _parentId = new("--parent-id") { Description = "Optional parent folder ID." };

            protected override IEnumerable<Option> CommandOptions() => [_name, _parentId];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateContractFolderAsync(new SaveContractFolderRequest
                {
                    Name = context.GetValue(_name)!,
                    ParentFolderId = context.GetValue(_parentId)
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (ContractFolderResponse)result;
                output.WriteLine(response.Message ?? "Folder created.");
                WriteFolderLine(output, response.Folder);
            }
        }

        private sealed class UpdateFolderHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "update";
            protected override string Description => "Rename or move a contract folder (requires CanCreateContract).";

            private readonly Option<int> _id = new("--id") { Description = "Folder ID.", Required = true };
            private readonly Option<string?> _name = new("--name") { Description = "Updated folder name." };
            private readonly Option<int?> _parentId = new("--parent-id") { Description = "Updated parent folder ID." };
            private readonly Option<bool> _root = new("--root") { Description = "Move folder to root." };

            protected override IEnumerable<Option> CommandOptions() => [_id, _name, _parentId, _root];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
            {
                var id = context.GetValue(_id);
                var all = (await client.ListContractFoldersAsync(all: true)).Folders;
                var existing = all.FirstOrDefault(f => f.Id == id)
                    ?? throw new ArgumentException($"Contract folder #{CliParsingHelper.FmtInt(id)} was not found.");

                var parentId = context.GetValue(_root)
                    ? null
                    : (context.GetValue(_parentId) ?? existing.ParentFolderId);

                return await client.UpdateContractFolderAsync(id, new SaveContractFolderRequest
                {
                    Name = context.GetValue(_name) ?? existing.Name,
                    ParentFolderId = parentId
                });
            }

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (ContractFolderResponse)result;
                output.WriteLine(response.Message ?? "Folder updated.");
                WriteFolderLine(output, response.Folder);
            }
        }

        private sealed class DeleteFolderHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "delete";
            protected override string Description => "Delete an empty contract folder (requires CanCreateContract).";

            private readonly Option<int> _id = new("--id") { Description = "Folder ID.", Required = true };

            protected override IEnumerable<Option> CommandOptions() => [_id];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.DeleteContractFolderAsync(context.GetValue(_id));

            protected override void WriteHumanOutput(TextWriter output, object result) =>
                output.WriteLine(((AiurResponse)result).Message ?? "Folder deleted.");
        }
    }

    private static void WriteFolderLine(TextWriter output, ContractFolderDto folder)
    {
        var parent = folder.ParentFolderId.HasValue
            ? $" (parent #{CliParsingHelper.FmtInt(folder.ParentFolderId.Value)})"
            : string.Empty;
        output.WriteLine(
            $"#{CliParsingHelper.FmtInt(folder.Id)}  {folder.Name}{parent} | Subfolders: {CliParsingHelper.FmtInt(folder.SubFolderCount)} | Contracts: {CliParsingHelper.FmtInt(folder.ContractCount)}");
    }

    private static void WriteContractLine(TextWriter output, ContractDto contract)
    {
        var visibility = contract.IsPublic ? "Public" : "Private";
        output.WriteLine(
            $"#{CliParsingHelper.FmtInt(contract.Id)}  [{contract.Status}/{visibility}] {contract.Name} | Key: {contract.HistoryKey} | {contract.FilePath}");
    }

    private static void WriteContractDetail(TextWriter output, ContractDto contract)
    {
        output.WriteLine($"ID:           #{CliParsingHelper.FmtInt(contract.Id)}");
        output.WriteLine($"Name:         {contract.Name}");
        output.WriteLine($"Status:       {contract.Status}");
        output.WriteLine($"Visibility:   {(contract.IsPublic ? "Public" : "Private")}");
        output.WriteLine($"Folder:       {(contract.FolderId.HasValue ? $"#{CliParsingHelper.FmtInt(contract.FolderId.Value)} {contract.FolderName}" : "(root)")}");
        output.WriteLine($"History Key:  {contract.HistoryKey}");
        output.WriteLine($"File Path:    {contract.FilePath}");
        output.WriteLine($"Download URL: {contract.DownloadUrl ?? "(none)"}");
        output.WriteLine($"OCR Attempts: {CliParsingHelper.FmtInt(contract.OcrAttemptCount)} (Empty: {CliParsingHelper.FmtInt(contract.EmptyResultCount)})");
    }

    private static void WriteOcrOutput(TextWriter output, ContractOcrResponse response)
    {
        output.WriteLine(
            $"Contract #{CliParsingHelper.FmtInt(response.ContractId)} | Attempts: {CliParsingHelper.FmtInt(response.OcrAttemptCount)} | Empty: {CliParsingHelper.FmtInt(response.EmptyResultCount)}");
        if (response.Result == null)
        {
            output.WriteLine("OCR Result: (none)");
            return;
        }

        output.WriteLine($"OCR Created: {CliParsingHelper.FmtDateTime(response.Result.CreateTime)}");
        if (!string.IsNullOrWhiteSpace(response.Result.PlainText))
        {
            output.WriteLine(response.Result.PlainText);
        }
    }
}
