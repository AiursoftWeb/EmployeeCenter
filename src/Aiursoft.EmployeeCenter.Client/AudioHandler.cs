using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class AudioHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "audio";
    protected override string Description => "Manage meeting recordings, transcripts, AI minutes, and sharing permissions.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env),
        new EditTranscriptHandler(env),
        new EditMinutesHandler(env),
        new RegenerateMinutesHandler(env),
        new RetryMediaHandler(env),
        new ResetAsrHandler(env),
        new SharesHandler(env),
        new ShareAddHandler(env),
        new ShareRemoveHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List accessible meeting recordings.";

        private readonly Option<int> _page = new("--page") { Description = "Page number (default: 1).", DefaultValueFactory = _ => 1 };
        private readonly Option<int> _pageSize = new("--page-size") { Description = "Page size (1-100, default: 20).", DefaultValueFactory = _ => 20 };
        protected override IEnumerable<Option> CommandOptions() => [_page, _pageSize];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListAudiosAsync(context.GetValue(_page), context.GetValue(_pageSize));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (AudioListResponse)result;
            output.WriteLine($"Audios (Page {CliParsingHelper.FmtInt(r.Page)}, Showing {CliParsingHelper.FmtInt(r.Audios.Count)} of {CliParsingHelper.FmtInt(r.TotalCount)}):");
            foreach (var a in r.Audios)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(a.Id)} [{a.MediaStatus}] {a.Name} | Perm: {a.Permission} | Transcript: {a.HasTranscript} | Minutes: {a.HasMeetingMinutes}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get recording details, transcript, and meeting minutes.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetAudioAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((AudioDetailResponse)result).Audio);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a meeting recording (requires CanManageAudio).";

        private readonly Option<string> _name = new("--name") { Description = "Recording title.", Required = true };
        private readonly Option<string?> _file = new("--file") { Description = "Local audio file to upload." };
        private readonly Option<string?> _path = new("--path") { Description = "Already-uploaded vault path (audio/...)." };
        protected override IEnumerable<Option> CommandOptions() => [_name, _file, _path];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var uploadedPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "audio", context.GetValue(_file), context.GetValue(_path));
            if (string.IsNullOrWhiteSpace(uploadedPath))
            {
                throw new ArgumentException("Either --file or --path is required.");
            }

            return await client.CreateAudioAsync(new CreateAudioRequest
            {
                Name = context.GetValue(_name)!,
                FilePath = uploadedPath
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((AudioDetailResponse)result).Audio);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Rename an audio recording or replace its audio file.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "New recording title." };
        private readonly Option<string?> _file = new("--file") { Description = "New local audio file to upload." };
        private readonly Option<string?> _path = new("--path") { Description = "New already-uploaded vault path (audio/...)." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _name, _file, _path];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var uploadedPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "audio", context.GetValue(_file), context.GetValue(_path));
            return await client.UpdateAudioAsync(context.GetValue(_id), new UpdateAudioRequest
            {
                Name = context.GetValue(_name),
                FilePath = uploadedPath
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((AudioDetailResponse)result).Audio);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete an audio recording.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteAudioAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Audio deleted.");
    }

    private sealed class EditTranscriptHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "edit-transcript";
        protected override string Description => "Update the plain text transcript of an audio recording.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        private readonly Option<string?> _text = new("--text") { Description = "Transcript text." };
        private readonly Option<string?> _textFile = new("--text-file") { Description = "Read transcript text from local file." };
        private readonly Option<int?> _expectedRev = new("--expected-revision") { Description = "Optional optimistic concurrency revision." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _text, _textFile, _expectedRev];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var text = await ResolveTextAsync(context.GetValue(_text), context.GetValue(_textFile), "--text", "--text-file");
            return await client.UpdateAudioTranscriptAsync(context.GetValue(_id), new UpdateAudioTranscriptRequest
            {
                PlainText = text,
                ExpectedRevision = context.GetValue(_expectedRev)
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((AudioDetailResponse)result).Audio);
    }

    private sealed class EditMinutesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "edit-minutes";
        protected override string Description => "Update the Markdown meeting minutes of an audio recording.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        private readonly Option<string?> _markdown = new("--markdown") { Description = "Meeting minutes Markdown." };
        private readonly Option<string?> _markdownFile = new("--markdown-file") { Description = "Read meeting minutes from local file." };
        private readonly Option<int?> _expectedRev = new("--expected-revision") { Description = "Optional expected transcript revision." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _markdown, _markdownFile, _expectedRev];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var md = await ResolveTextAsync(context.GetValue(_markdown), context.GetValue(_markdownFile), "--markdown", "--markdown-file");
            return await client.UpdateAudioMeetingMinutesAsync(context.GetValue(_id), new UpdateAudioMeetingMinutesRequest
            {
                MeetingMinutesMarkdown = md,
                ExpectedTranscriptRevision = context.GetValue(_expectedRev)
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((AudioDetailResponse)result).Audio);
    }

    private sealed class RegenerateMinutesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "regenerate-minutes";
        protected override string Description => "Queue regeneration of AI meeting minutes.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RegenerateAudioMeetingMinutesAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (AudioActionResponse)result;
            output.WriteLine($"{r.Message} (Queued={r.Queued})");
        }
    }

    private sealed class RetryMediaHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "retry-media";
        protected override string Description => "Retry failed media transcoding.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RetryAudioMediaAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (AudioActionResponse)result;
            output.WriteLine($"{r.Message} (Queued={r.Queued})");
        }
    }

    private sealed class ResetAsrHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "reset-asr";
        protected override string Description => "Reset transcript/segments and re-queue ASR transcription.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ResetAudioAsrAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (AudioActionResponse)result;
            output.WriteLine($"{r.Message} (Queued={r.Queued})");
        }
    }

    private sealed class SharesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "shares";
        protected override string Description => "List shares for an audio recording.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListAudioSharesAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (AudioShareListResponse)result;
            output.WriteLine($"Shares for Audio #{CliParsingHelper.FmtInt(r.AudioId)} ({r.AudioName}) ({CliParsingHelper.FmtInt(r.Shares.Count)}):");
            foreach (var s in r.Shares)
            {
                var target = s.SharedWithUserId != null
                    ? $"User {s.SharedWithUserDisplayName ?? s.SharedWithUserId}"
                    : $"Role {s.SharedWithRoleName ?? s.SharedWithRoleId}";
                output.WriteLine($"  #{CliParsingHelper.FmtInt(s.Id)} [{s.Permission}] {target}");
            }
        }
    }

    private sealed class ShareAddHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "share-add";
        protected override string Description => "Share an audio recording with a user or role.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        private readonly Option<string?> _userId = new("--user-id") { Description = "Target user ID." };
        private readonly Option<string?> _roleId = new("--role-id") { Description = "Target role ID." };
        private readonly Option<string> _permission = new("--permission") { Description = "Permission: ReadOnly or Editable.", DefaultValueFactory = _ => "ReadOnly" };
        protected override IEnumerable<Option> CommandOptions() => [_id, _userId, _roleId, _permission];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.AddAudioShareAsync(context.GetValue(_id), new AddAudioShareRequest
            {
                TargetUserId = context.GetValue(_userId),
                TargetRoleId = context.GetValue(_roleId),
                Permission = context.GetValue(_permission) ?? "ReadOnly"
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var s = ((AudioShareDetailResponse)result).Share;
            output.WriteLine($"Share #{CliParsingHelper.FmtInt(s.Id)} created [{s.Permission}].");
        }
    }

    private sealed class ShareRemoveHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "share-remove";
        protected override string Description => "Remove a share from an audio recording.";

        private readonly Option<int> _id = new("--id") { Description = "Audio ID.", Required = true };
        private readonly Option<int> _shareId = new("--share-id") { Description = "Share ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id, _shareId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RemoveAudioShareAsync(context.GetValue(_id), context.GetValue(_shareId));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Audio share removed.");
    }

    private static async Task<string> ResolveTextAsync(string? inlineValue, string? filePath, string inlineOpt, string fileOpt)
    {
        if (!string.IsNullOrWhiteSpace(inlineValue) && !string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException($"Specify either {inlineOpt} or {fileOpt}, not both.");
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath)) throw new ArgumentException($"File not found: {filePath}");
            return await File.ReadAllTextAsync(filePath);
        }
        if (string.IsNullOrWhiteSpace(inlineValue))
            throw new ArgumentException($"Either {inlineOpt} or {fileOpt} is required.");
        return inlineValue;
    }

    private static void WriteDetail(TextWriter output, AudioDetailDto a)
    {
        output.WriteLine($"Audio #{CliParsingHelper.FmtInt(a.Id)} [{a.MediaStatus}]: {a.Name}");
        output.WriteLine($"  Owner: {a.OwnerDisplayName ?? a.OwnerId ?? "-"} | Perm: {a.Permission} | CanManage: {a.CanManage}");
        output.WriteLine($"  File: {a.FilePath} | TranscriptRev: {CliParsingHelper.FmtInt(a.TranscriptRevision)} | MinutesRev: {CliParsingHelper.FmtInt(a.MeetingMinutesTranscriptRevision)} (Outdated={a.MeetingMinutesOutdated})");
        if (!string.IsNullOrWhiteSpace(a.PlainText))
        {
            output.WriteLine("--- Transcript ---");
            output.WriteLine(a.PlainText);
        }
        if (!string.IsNullOrWhiteSpace(a.MeetingMinutesMarkdown))
        {
            output.WriteLine("--- Meeting Minutes ---");
            output.WriteLine(a.MeetingMinutesMarkdown);
        }
    }
}
