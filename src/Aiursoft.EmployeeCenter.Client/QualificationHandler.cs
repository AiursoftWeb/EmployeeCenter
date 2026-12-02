using System.CommandLine;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class QualificationHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "qualification";
    protected override string Description => "Manage business qualifications, watermarked issuance, and leak detection.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new CreateHandler(env),
        new RetireHandler(env),
        new EnableHandler(env),
        new ApplyHandler(env),
        new RecordsHandler(env),
        new RecordGetHandler(env),
        new DownloadLinkHandler(env),
        new DetectHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List active qualifications (or --include-retired with CanManageQualifications).";

        private readonly Option<bool> _includeRetired = new("--include-retired") { Description = "Include retired qualifications (admin)." };
        protected override IEnumerable<Option> CommandOptions() => [_includeRetired];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListQualificationsAsync(context.GetValue(_includeRetired));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (QualificationListResponse)result;
            output.WriteLine($"Business Qualifications ({CliParsingHelper.FmtInt(r.Qualifications.Count)}):");
            if (r.Qualifications.Count == 0)
            {
                output.WriteLine("  (none)");
                return;
            }

            foreach (var q in r.Qualifications)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(q.Id)} [{(q.IsActive ? "Active" : "Retired")}] {q.Name} v{q.Version} | Company: {q.CompanyName ?? "#" + CliParsingHelper.FmtInt(q.CompanyEntityId)}");
            }
        }
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Register a new business qualification original image (requires CanManageQualifications).";

        private readonly Option<int> _companyId = new("--company-id") { Description = "Company entity ID.", Required = true };
        private readonly Option<string> _name = new("--name") { Description = "Qualification name.", Required = true };
        private readonly Option<string> _version = new("--version") { Description = "Version label.", Required = true };
        private readonly Option<string?> _file = new("--file") { Description = "Local PNG/JPEG original file to upload." };
        private readonly Option<string?> _path = new("--path") { Description = "Already-uploaded vault path (qualification purpose)." };
        protected override IEnumerable<Option> CommandOptions() => [_companyId, _name, _version, _file, _path];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var uploadedPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "qualification", context.GetValue(_file), context.GetValue(_path));
            if (string.IsNullOrWhiteSpace(uploadedPath))
            {
                throw new ArgumentException("Either --file or --path is required.");
            }

            return await client.CreateQualificationAsync(new CreateQualificationRequest
            {
                CompanyEntityId = context.GetValue(_companyId),
                Name = context.GetValue(_name)!,
                Version = context.GetValue(_version)!,
                OriginalPath = uploadedPath
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var q = ((QualificationDetailResponse)result).Qualification;
            output.WriteLine($"Qualification #{CliParsingHelper.FmtInt(q.Id)} created: {q.Name} v{q.Version} (SHA256: {q.OriginalSha256})");
        }
    }

    private sealed class RetireHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "retire";
        protected override string Description => "Retire a qualification.";

        private readonly Option<int> _id = new("--id") { Description = "Qualification ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RetireQualificationAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var q = ((QualificationDetailResponse)result).Qualification;
            output.WriteLine($"Qualification #{CliParsingHelper.FmtInt(q.Id)} retired.");
        }
    }

    private sealed class EnableHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "enable";
        protected override string Description => "Re-enable a retired qualification.";

        private readonly Option<int> _id = new("--id") { Description = "Qualification ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.EnableQualificationAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var q = ((QualificationDetailResponse)result).Qualification;
            output.WriteLine($"Qualification #{CliParsingHelper.FmtInt(q.Id)} enabled.");
        }
    }

    private sealed class ApplyHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "apply";
        protected override string Description => "Generate a watermarked copy of a business qualification.";

        private readonly Option<int> _id = new("--id") { Description = "Qualification ID.", Required = true };
        private readonly Option<string> _purpose = new("--purpose") { Description = "Usage purpose (4-120 chars).", Required = true };
        private readonly Option<string> _recipient = new("--recipient") { Description = "Recipient name/organization (2-100 chars).", Required = true };
        private readonly Option<string> _language = new("--language") { Description = "Watermark language ('auto' or culture code).", DefaultValueFactory = _ => "auto" };
        protected override IEnumerable<Option> CommandOptions() => [_id, _purpose, _recipient, _language];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ApplyQualificationAsync(new ApplyQualificationRequest
            {
                QualificationId = context.GetValue(_id),
                Purpose = context.GetValue(_purpose)!,
                Recipient = context.GetValue(_recipient)!,
                WatermarkLanguage = context.GetValue(_language) ?? "auto"
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteRecordDetail(output, (QualificationDownloadDetailResponse)result);
    }

    private sealed class RecordsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "records";
        protected override string Description => "List qualification issuance records.";

        private readonly Option<bool> _all = new("--all") { Description = "List all employees' records (requires CanManageQualifications)." };
        private readonly Option<string?> _query = new("--query") { Description = "Search by trace ID, applicant, purpose, or recipient." };
        private readonly Option<int> _page = new("--page") { Description = "Page number (default: 1).", DefaultValueFactory = _ => 1 };
        protected override IEnumerable<Option> CommandOptions() => [_all, _query, _page];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListQualificationRecordsAsync(context.GetValue(_all), context.GetValue(_query), context.GetValue(_page));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (QualificationDownloadListResponse)result;
            output.WriteLine($"Qualification Issuance Records (Page {CliParsingHelper.FmtInt(r.Page)}, HasNext={r.HasNextPage}, Count={CliParsingHelper.FmtInt(r.Records.Count)}):");
            foreach (var rec in r.Records)
            {
                output.WriteLine($"  {rec.Id} | {rec.QualificationName} v{rec.Version} | Applicant: {rec.ApplicantName} | Recipient: {rec.Recipient} | Links: {CliParsingHelper.FmtInt(rec.LinkIssuedCount)}");
            }
        }
    }

    private sealed class RecordGetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "record-get";
        protected override string Description => "Get a qualification issuance record by trace ID.";

        private readonly Option<Guid> _id = new("--id") { Description = "Issuance record GUID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetQualificationRecordAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteRecordDetail(output, (QualificationDownloadDetailResponse)result);
    }

    private sealed class DownloadLinkHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "download-link";
        protected override string Description => "Issue a 60-minute signed Vault ZIP download URL for an issuance record.";

        private readonly Option<Guid> _id = new("--id") { Description = "Issuance record GUID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.IssueQualificationDownloadLinkAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (QualificationDownloadLinkResponse)result;
            output.WriteLine($"Record: {r.RecordId}");
            output.WriteLine($"Download URL (expires in {CliParsingHelper.FmtInt(r.ExpiresInMinutes)}m): {r.DownloadUrl}");
        }
    }

    private sealed class DetectHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "detect";
        protected override string Description => "Detect an invisible watermark trace ID in an image (requires CanManageQualifications).";

        private readonly Option<string?> _file = new("--file") { Description = "Local PNG/JPEG file to inspect." };
        private readonly Option<string?> _path = new("--path") { Description = "Already-uploaded vault path (qualification-detection purpose)." };
        protected override IEnumerable<Option> CommandOptions() => [_file, _path];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var uploadedPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "qualification-detection", context.GetValue(_file), context.GetValue(_path));
            if (string.IsNullOrWhiteSpace(uploadedPath))
            {
                throw new ArgumentException("Either --file or --path is required.");
            }

            return await client.DetectQualificationLeakAsync(new DetectQualificationRequest { ImagePath = uploadedPath });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (QualificationDetectResponse)result;
            output.WriteLine($"Detected: {r.Detected} | TraceId: {(r.TraceId.HasValue ? r.TraceId.Value.ToString() : "-")}");
            if (r.MatchedRecord != null)
            {
                var m = r.MatchedRecord;
                output.WriteLine($"  Matched: {m.QualificationName} v{m.Version} | Applicant: {m.ApplicantName} | Recipient: {m.Recipient} | Purpose: {m.Purpose}");
            }
        }
    }

    private static void WriteRecordDetail(TextWriter output, QualificationDownloadDetailResponse resp)
    {
        var rec = resp.Record;
        output.WriteLine($"Qualification Record {rec.Id}");
        output.WriteLine($"  Qualification: {rec.QualificationName} v{rec.Version} ({rec.CompanyName})");
        output.WriteLine($"  Applicant: {rec.ApplicantName} ({rec.ApplicantId})");
        output.WriteLine($"  Recipient: {rec.Recipient} | Purpose: {rec.Purpose}");
        output.WriteLine($"  Generated SHA256: {rec.GeneratedSha256} | Links Issued: {CliParsingHelper.FmtInt(rec.LinkIssuedCount)}");
        if (resp.LinkIssues.Count > 0)
        {
            output.WriteLine($"  Link Issue Audit ({CliParsingHelper.FmtInt(resp.LinkIssues.Count)}):");
            foreach (var issue in resp.LinkIssues)
            {
                output.WriteLine($"    - {CliParsingHelper.FmtDateTime(issue.IssuedAt)} UTC to {issue.IssuedToName} ({issue.IssuedToId})");
            }
        }
    }
}
