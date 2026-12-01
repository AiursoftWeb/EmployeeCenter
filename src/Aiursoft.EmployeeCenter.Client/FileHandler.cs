using System.CommandLine;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class FileHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "file";
    protected override string Description => "Upload or download EmployeeCenter files using signed grants.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new UploadHandler(env),
        new DownloadHandler(env)
    ];

    private sealed class UploadHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "upload";
        protected override string Description => "Request a signed upload grant for a purpose and upload a local file.";

        private readonly Option<string> _purpose = new("--purpose")
        {
            Description = "Target upload purpose (e.g. avatar, reimbursement, ledger-invoice, contract, audio).",
            Required = true
        };

        private readonly Option<string> _file = new("--file")
        {
            Description = "Local file path to upload.",
            Required = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_purpose, _file];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var purpose = context.GetValue(_purpose)!;
            var filePath = context.GetValue(_file)!;
            if (!File.Exists(filePath))
            {
                throw new ArgumentException($"Local file does not exist: {filePath}");
            }

            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return await client.UploadFileAsync(purpose, stream, Path.GetFileName(filePath));
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var uploaded = (UploadedFileResult)result;
            output.WriteLine($"Path:         {uploaded.Path}");
            output.WriteLine($"InternetPath: {uploaded.InternetPath}");
        }
    }

    private sealed class DownloadHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "download";
        protected override string Description => "Download a file from EmployeeCenter using a signed or relative URL.";

        private readonly Option<string> _url = new("--url")
        {
            Description = "Same-origin download URL or relative path (e.g. /download/... or /download-private/...?token=...).",
            Required = true
        };

        private readonly Option<string> _output = new("--output")
        {
            Description = "Local output file path.",
            Required = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_url, _output];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var url = context.GetValue(_url)!;
            var destinationPath = Path.GetFullPath(context.GetValue(_output)!);
            var directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = Path.Combine(directory ?? ".", $".empl-dl-{Guid.NewGuid():N}.tmp");
            try
            {
                long bytes;
                await using (var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    bytes = await client.DownloadFileAsync(url, destination);
                }

                File.Move(tempPath, destinationPath, overwrite: true);
                return new DownloadedFileSummary(destinationPath, bytes);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var summary = (DownloadedFileSummary)result;
            output.WriteLine($"Saved: {summary.OutputPath} ({summary.Bytes:N0} bytes)");
        }
    }

    private sealed record DownloadedFileSummary(string OutputPath, long Bytes);
}
