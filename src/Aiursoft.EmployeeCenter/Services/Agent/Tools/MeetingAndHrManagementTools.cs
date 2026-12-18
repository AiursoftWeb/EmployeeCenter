using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.Agent.Tools;

public sealed class SearchMeetingTranscriptsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_meeting_transcripts";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search meeting recordings, transcripts, and meeting minutes that the current user is authorized to access (all recordings with CanManageAudio, or only owned/shared recordings otherwise).",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["query"] = StringParam("Optional keyword matching meeting name, transcript text, or meeting minutes."),
            ["limit"] = IntegerParam("Maximum recordings to return (1-30, default 15).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var queryText = ReadString(arguments, "query");
        var limit = ReadLimit(arguments, 15, 30);

        var isAudioManager = Actor.HasPermission(AppPermissionNames.CanManageAudio);
        IQueryable<Audio> query = dbContext.Audios.AsNoTracking();

        // Row-level isolation matching AudioController.Index.
        if (!isAudioManager)
        {
            var userId = Actor.UserId;
            var roleIds = Actor.RoleIds;
            query = query.Where(a =>
                a.OwnerId == userId ||
                a.AudioShares.Any(s =>
                    s.SharedWithUserId == userId ||
                    (s.SharedWithRoleId != null && roleIds.Contains(s.SharedWithRoleId))));
        }

        if (!string.IsNullOrWhiteSpace(queryText))
        {
            query = query.Where(a =>
                a.Name.Contains(queryText) ||
                (a.AsrResult != null && (
                    a.AsrResult.PlainText.Contains(queryText) ||
                    (a.AsrResult.MeetingMinutesMarkdown != null && a.AsrResult.MeetingMinutesMarkdown.Contains(queryText)))));
        }

        var rows = await query
            .OrderByDescending(a => a.CreateTime)
            .Take(limit)
            .Select(a => new
            {
                a.Id,
                a.Name,
                CreatedAtUtc = a.CreateTime.ToString("yyyy-MM-dd"),
                Owner = a.Owner != null ? a.Owner.DisplayName : null,
                PlainText = a.AsrResult != null ? a.AsrResult.PlainText : null,
                Minutes = a.AsrResult != null ? a.AsrResult.MeetingMinutesMarkdown : null
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Scope = isAudioManager ? "AllRecordings" : "OwnedOrSharedWithMe",
            Count = rows.Count,
            Meetings = rows.Select(r => new
            {
                r.Id,
                r.Name,
                r.CreatedAtUtc,
                r.Owner,
                HasTranscript = !string.IsNullOrWhiteSpace(r.PlainText),
                HasMeetingMinutes = !string.IsNullOrWhiteSpace(r.Minutes),
                MinutesExcerpt = BuildSnippet(r.Minutes, queryText, 300),
                TranscriptExcerpt = BuildSnippet(r.PlainText, queryText, 300)
            })
        });
    }
}

public sealed class ReadMeetingMinutesAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "read_meeting_minutes";
    private const int ChunkSize = 6000;

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Read the meeting minutes and/or raw transcript of a specific audio recording by audioId. Enforces CanManageAudio or owner/share row-level access.",
        ObjectSchema(
            new Dictionary<string, JObject>
            {
                ["audioId"] = IntegerParam("The audio recording ID."),
                ["includeTranscript"] = BooleanParam("Whether to include the raw transcript text (default false; returns meeting minutes first)."),
                ["offset"] = IntegerParam("Optional starting character offset for transcript pagination (default 0).")
            },
            required: ["audioId"]));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var audioId = ReadInt(arguments, "audioId");
        if (!audioId.HasValue)
        {
            return ErrorResult("audioId is required.");
        }

        var includeTranscript = ReadBool(arguments, "includeTranscript") ?? false;
        var isAudioManager = Actor.HasPermission(AppPermissionNames.CanManageAudio);
        var userId = Actor.UserId;
        var roleIds = Actor.RoleIds;

        IQueryable<Audio> query = dbContext.Audios.AsNoTracking().Where(a => a.Id == audioId.Value);
        if (!isAudioManager)
        {
            query = query.Where(a =>
                a.OwnerId == userId ||
                a.AudioShares.Any(s =>
                    s.SharedWithUserId == userId ||
                    (s.SharedWithRoleId != null && roleIds.Contains(s.SharedWithRoleId))));
        }

        var audio = await query
            .Select(a => new
            {
                a.Id,
                a.Name,
                CreatedAtUtc = a.CreateTime.ToString("yyyy-MM-dd"),
                Owner = a.Owner != null ? a.Owner.DisplayName : null,
                PlainText = a.AsrResult != null ? a.AsrResult.PlainText : null,
                Minutes = a.AsrResult != null ? a.AsrResult.MeetingMinutesMarkdown : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (audio is null)
        {
            return ErrorResult($"Meeting recording #{audioId.Value} was not found or you do not have permission to access it.");
        }

        var transcript = audio.PlainText ?? string.Empty;
        string? transcriptChunk = null;
        int? nextOffset = null;
        var offset = 0;
        var hasMore = false;
        if (includeTranscript)
        {
            offset = Math.Clamp(ReadInt(arguments, "offset") ?? 0, 0, transcript.Length);
            var length = Math.Min(ChunkSize, transcript.Length - offset);
            transcriptChunk = transcript.Substring(offset, length);
            var end = offset + length;
            hasMore = end < transcript.Length;
            nextOffset = hasMore ? end : null;
        }

        return JToken.FromObject(new
        {
            audio.Id,
            audio.Name,
            audio.CreatedAtUtc,
            audio.Owner,
            MeetingMinutesMarkdown = Truncate(audio.Minutes, 6000),
            TranscriptTotalLength = transcript.Length,
            TranscriptOffset = includeTranscript ? (int?)offset : null,
            TranscriptHasMore = includeTranscript && hasMore,
            TranscriptNextOffset = nextOffset,
            TranscriptChunk = transcriptChunk
        });
    }
}

public sealed class SearchTeamWeeklyReportsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_team_weekly_reports";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search weekly reports across all employees by employee name, keyword, or date range. Requires CanManageAnyoneWeeklyReport permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["employeeName"] = StringParam("Optional employee display name or username filter."),
            ["keyword"] = StringParam("Optional keyword within report content."),
            ["fromDate"] = StringParam("Optional start week date (YYYY-MM-DD)."),
            ["toDate"] = StringParam("Optional end week date (YYYY-MM-DD)."),
            ["limit"] = IntegerParam("Maximum reports to return (1-30, default 15).")
        }));

    protected override void EnsureAuthorized() =>
        Actor.EnsurePermission(AppPermissionNames.CanManageAnyoneWeeklyReport);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var employeeName = ReadString(arguments, "employeeName");
        var keyword = ReadString(arguments, "keyword");
        var fromDate = ReadUtcDate(arguments, "fromDate");
        var toDate = ReadUtcDate(arguments, "toDate");
        var limit = ReadLimit(arguments, 15, 30);

        var query = dbContext.WeeklyReports.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(employeeName))
        {
            query = query.Where(w =>
                w.User != null && (
                    w.User.DisplayName.Contains(employeeName) ||
                    (w.User.UserName != null && w.User.UserName.Contains(employeeName))));
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(w => w.Content.Contains(keyword));
        }

        if (fromDate.HasValue)
        {
            query = query.Where(w => w.WeekStartDate >= fromDate.Value);
        }

        if (toDate.HasValue && toDate.Value.Date < DateTime.MaxValue.Date)
        {
            var endExclusive = toDate.Value.Date.AddDays(1);
            query = query.Where(w => w.WeekStartDate < endExclusive);
        }

        var rows = await query
            .OrderByDescending(w => w.WeekStartDate)
            .Take(limit)
            .Select(w => new
            {
                w.Id,
                EmployeeName = w.User != null ? w.User.DisplayName : null,
                WeekStartDate = w.WeekStartDate.ToString("yyyy-MM-dd"),
                w.Content,
                Requirements = w.WeeklyReportRequirements.Select(r => new
                {
                    r.RequirementId,
                    Title = r.Requirement != null ? r.Requirement.Title : null,
                    r.Hours
                }).ToList()
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = rows.Count,
            Reports = rows.Select(r => new
            {
                r.Id,
                r.EmployeeName,
                r.WeekStartDate,
                Content = Truncate(r.Content, 1200),
                r.Requirements
            })
        });
    }
}

public sealed class SearchLeaveApplicationsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_leave_applications";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search employee leave applications and leave balances across the company for leave approval review. Requires CanApproveAnyLeave permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["employeeName"] = StringParam("Optional employee display name filter."),
            ["status"] = StringParam("Optional status filter: Pending, Approved, Rejected, or Withdrawn."),
            ["year"] = IntegerParam("Optional calendar year filter."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanApproveAnyLeave);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var employeeName = ReadString(arguments, "employeeName");
        var status = ReadString(arguments, "status");
        var year = ReadInt(arguments, "year");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.LeaveApplications.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(employeeName))
        {
            query = query.Where(la => la.User != null && la.User.DisplayName.Contains(employeeName));
        }

        if (year.HasValue)
        {
            query = query.Where(la => la.StartDate.Year == year.Value);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = status.ToLowerInvariant() switch
            {
                "pending" => query.Where(la => !la.IsWithdrawn && la.IsPending),
                "approved" => query.Where(la => !la.IsWithdrawn && !la.IsPending && la.IsApproved),
                "rejected" => query.Where(la => !la.IsWithdrawn && !la.IsPending && !la.IsApproved),
                "withdrawn" => query.Where(la => la.IsWithdrawn),
                _ => query
            };
        }

        var applications = await query
            .OrderByDescending(la => la.SubmittedAt)
            .Take(limit)
            .Select(la => new
            {
                la.Id,
                EmployeeName = la.User != null ? la.User.DisplayName : null,
                LeaveType = la.LeaveType.ToString(),
                StartDate = la.StartDate.ToString("yyyy-MM-dd"),
                EndDate = la.EndDate.ToString("yyyy-MM-dd"),
                la.TotalDays,
                Status = la.IsWithdrawn ? "Withdrawn" : la.IsPending ? "Pending" : la.IsApproved ? "Approved" : "Rejected",
                la.Reason,
                ReviewedBy = la.ReviewedBy != null ? la.ReviewedBy.DisplayName : null,
                SubmittedAtUtc = la.SubmittedAt.ToString("yyyy-MM-dd")
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = applications.Count,
            Applications = applications
        });
    }
}

public sealed class SearchReimbursementsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_reimbursements";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search company-wide employee expense reimbursement requests for approval review. Requires CanApproveReimbursement permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["employeeName"] = StringParam("Optional submitter display name filter."),
            ["status"] = StringParam("Optional status: Draft, Applying, Reimbursed, Revoked, or Rejected."),
            ["keyword"] = StringParam("Optional keyword matching purpose or category."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanApproveReimbursement);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var employeeName = ReadString(arguments, "employeeName");
        var statusRaw = ReadString(arguments, "status");
        var keyword = ReadString(arguments, "keyword");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.Reimbursements.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(employeeName))
        {
            query = query.Where(r => r.Submitter != null && r.Submitter.DisplayName.Contains(employeeName));
        }

        if (!string.IsNullOrWhiteSpace(statusRaw) &&
            Enum.TryParse<ReimbursementStatus>(statusRaw, ignoreCase: true, out var status))
        {
            query = query.Where(r => r.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(r => r.Purpose.Contains(keyword) || r.Category.Contains(keyword));
        }

        var items = await query
            .OrderByDescending(r => r.SubmittedAt)
            .Take(limit)
            .Select(r => new
            {
                r.Id,
                SubmitterName = r.Submitter != null ? r.Submitter.DisplayName : null,
                ExpenseDate = r.ExpenseTime.ToString("yyyy-MM-dd"),
                SubmittedAtUtc = r.SubmittedAt.ToString("yyyy-MM-dd"),
                r.Category,
                r.Purpose,
                r.Amount,
                r.Currency,
                Status = r.Status.ToString(),
                r.Comment,
                ReviewedBy = r.ReviewedBy != null ? r.ReviewedBy.DisplayName : null
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = items.Count,
            Reimbursements = items
        });
    }
}

public sealed class QueryPayrollSummaryAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "query_payroll_summary";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Query paginated and masked payroll records and aggregate summaries by year/month/employee. Requires CanManagePayroll permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["year"] = IntegerParam("Optional target year."),
            ["month"] = IntegerParam("Optional target month (1-12)."),
            ["employeeName"] = StringParam("Optional employee display name filter."),
            ["page"] = IntegerParam("Page number starting at 1 (default 1)."),
            ["limit"] = IntegerParam("Items per page (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanManagePayroll);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var year = ReadInt(arguments, "year");
        var month = ReadInt(arguments, "month");
        var employeeName = ReadString(arguments, "employeeName");
        var page = ReadPage(arguments);
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.Payrolls.AsNoTracking();
        if (year.HasValue)
        {
            query = query.Where(p => p.TargetMonth.Year == year.Value);
        }

        if (month is >= 1 and <= 12)
        {
            query = query.Where(p => p.TargetMonth.Month == month.Value);
        }

        if (!string.IsNullOrWhiteSpace(employeeName))
        {
            query = query.Where(p => p.Owner != null && p.Owner.DisplayName.Contains(employeeName));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var totalsByCurrency = await query
            .GroupBy(p => p.Currency)
            .Select(g => new
            {
                Currency = g.Key,
                RecordCount = g.Count(),
                TotalNetAmount = g.Sum(p => p.TotalAmount),
                TotalBaseSalary = g.Sum(p => p.BaseSalary),
                TotalPersonalIncomeTax = g.Sum(p => p.PersonalIncomeTax)
            })
            .ToListAsync(cancellationToken);

        var rows = await query
            .OrderByDescending(p => p.TargetMonth)
            .ThenBy(p => p.Id)
            .Skip((page - 1) * limit)
            .Take(limit)
            .Select(p => new
            {
                p.Id,
                EmployeeName = p.Owner != null ? p.Owner.DisplayName : null,
                TargetMonth = p.TargetMonth.ToString("yyyy-MM"),
                p.Currency,
                p.TotalAmount,
                p.BaseSalary,
                p.JobSalary,
                p.PerformanceBonus,
                p.PersonalIncomeTax,
                p.BankName,
                p.BankAccount
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            TotalCount = totalCount,
            Page = page,
            Limit = limit,
            TotalsByCurrency = totalsByCurrency,
            Records = rows.Select(p => new
            {
                p.Id,
                p.EmployeeName,
                p.TargetMonth,
                p.Currency,
                p.TotalAmount,
                p.BaseSalary,
                p.JobSalary,
                p.PerformanceBonus,
                p.PersonalIncomeTax,
                p.BankName,
                BankAccountMasked = MaskBankAccount(p.BankAccount)
            })
        });
    }
}
