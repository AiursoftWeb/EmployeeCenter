using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.Agent.Tools;

public sealed class GetMyProfileAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_my_profile";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get the currently signed-in employee's own sanitized profile, job title/level, signing company entity, manager, and direct reports. Never returns password hashes, security stamps, bank accounts, or base salary.",
        ObjectSchema());

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var currentUserId = Actor.UserId;
        var user = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == currentUserId)
            .Select(u => new
            {
                u.DisplayName,
                u.UserName,
                u.Email,
                u.Title,
                u.JobLevel,
                u.CreationTime,
                SigningEntityName = u.SigningEntity != null ? u.SigningEntity.CompanyName : null,
                Manager = u.Manager != null
                    ? new { u.Manager.DisplayName, u.Manager.Title, u.Manager.Email }
                    : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (user is null)
        {
            return ErrorResult("User profile not found.");
        }

        var directReports = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.ManagerId == currentUserId)
            .OrderBy(u => u.DisplayName)
            .Take(50)
            .Select(u => new
            {
                u.DisplayName,
                u.Title,
                u.JobLevel,
                u.Email
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            user.DisplayName,
            user.UserName,
            user.Email,
            user.Title,
            user.JobLevel,
            JoinedAtUtc = user.CreationTime.ToString("yyyy-MM-dd"),
            user.SigningEntityName,
            user.Manager,
            DirectReportsCount = directReports.Count,
            DirectReports = directReports
        });
    }
}

public sealed class GetMyLeaveStatusAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext,
    LeaveBalanceService leaveBalanceService) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_my_leave_status";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get the currently signed-in employee's own leave balances (annual and sick leave), recent leave applications, and company adjusted holidays/workdays.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["year"] = IntegerParam("Optional calendar year (defaults to current UTC year)."),
            ["limit"] = IntegerParam("Maximum number of leave applications to return (1-50, default 20).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var currentUserId = Actor.UserId;
        var year = Math.Clamp(ReadInt(arguments, "year") ?? DateTime.UtcNow.Year, 2000, 2100);
        var limit = ReadLimit(arguments, 20, 50);

        var (carriedRemaining, currentRemaining) = await leaveBalanceService.GetRemainingByTypeAsync(currentUserId, year);
        var remainingSick = await leaveBalanceService.GetRemainingSickLeaveAsync(currentUserId, year);

        var balance = await dbContext.LeaveBalances
            .AsNoTracking()
            .Where(lb => lb.UserId == currentUserId && lb.Year == year)
            .Select(lb => new
            {
                lb.Year,
                lb.AnnualLeaveAllocation,
                lb.CarriedOverAnnualLeave,
                lb.SickLeaveAllocation
            })
            .FirstOrDefaultAsync(cancellationToken);

        var applications = await dbContext.LeaveApplications
            .AsNoTracking()
            .Where(la => la.UserId == currentUserId)
            .OrderByDescending(la => la.StartDate)
            .Take(limit)
            .Select(la => new
            {
                la.Id,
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

        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = yearStart.AddYears(1);
        var adjustedHolidays = await dbContext.AdjustedHolidays
            .AsNoTracking()
            .Where(h => h.Date >= yearStart && h.Date < yearEnd)
            .OrderBy(h => h.Date)
            .Take(50)
            .Select(h => new
            {
                Date = h.Date.ToString("yyyy-MM-dd"),
                Type = h.Type.ToString(),
                h.Reason
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Year = year,
            Balance = new
            {
                AnnualLeaveAllocation = balance?.AnnualLeaveAllocation ?? 0m,
                CarriedOverAnnualLeave = balance?.CarriedOverAnnualLeave ?? 0m,
                RemainingCarriedOverAnnualLeave = Math.Max(0m, carriedRemaining),
                RemainingCurrentYearAnnualLeave = Math.Max(0m, currentRemaining),
                TotalRemainingAnnualLeave = Math.Max(0m, carriedRemaining + currentRemaining),
                SickLeaveAllocation = balance?.SickLeaveAllocation ?? 0m,
                RemainingSickLeave = remainingSick
            },
            Applications = applications,
            AdjustedHolidays = adjustedHolidays
        });
    }
}

public sealed class GetMyPayrollsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_my_payrolls";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get the currently signed-in employee's own payroll records, optionally filtered by year and/or month. Bank account numbers are masked.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["year"] = IntegerParam("Optional target year (e.g. 2026)."),
            ["month"] = IntegerParam("Optional target month (1-12)."),
            ["limit"] = IntegerParam("Maximum number of payrolls to return (1-24, default 12).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var currentUserId = Actor.UserId;
        var year = ReadInt(arguments, "year");
        var month = ReadInt(arguments, "month");
        var limit = ReadLimit(arguments, 12, 24);

        var query = dbContext.Payrolls
            .AsNoTracking()
            .Where(p => p.OwnerId == currentUserId);

        if (year.HasValue)
        {
            query = query.Where(p => p.TargetMonth.Year == year.Value);
        }

        if (month is >= 1 and <= 12)
        {
            query = query.Where(p => p.TargetMonth.Month == month.Value);
        }

        var rows = await query
            .OrderByDescending(p => p.TargetMonth)
            .Take(limit)
            .Select(p => new
            {
                p.Id,
                TargetMonth = p.TargetMonth.ToString("yyyy-MM"),
                p.Currency,
                p.TotalAmount,
                p.BaseSalary,
                p.JobSalary,
                p.PerformanceBonus,
                p.Overtime,
                p.FullAttendance,
                p.OtherAllowances,
                p.LateEarly,
                p.SickLeave,
                p.AdministrativeFines,
                p.PensionPersonal,
                p.MedicalPersonal,
                p.UnemploymentPersonal,
                p.HousingFundPersonal,
                p.SpecialAdditionalDeduction,
                p.PersonalIncomeTax,
                p.BankName,
                p.BankAccount,
                p.Content
            })
            .ToListAsync(cancellationToken);

        var sanitized = rows.Select(p => new
        {
            p.Id,
            p.TargetMonth,
            p.Currency,
            p.TotalAmount,
            p.BaseSalary,
            p.JobSalary,
            p.PerformanceBonus,
            p.Overtime,
            p.FullAttendance,
            p.OtherAllowances,
            p.LateEarly,
            p.SickLeave,
            p.AdministrativeFines,
            p.PensionPersonal,
            p.MedicalPersonal,
            p.UnemploymentPersonal,
            p.HousingFundPersonal,
            p.SpecialAdditionalDeduction,
            p.PersonalIncomeTax,
            p.BankName,
            BankAccountMasked = MaskBankAccount(p.BankAccount),
            Notes = Truncate(p.Content, 800)
        }).ToList();

        return JToken.FromObject(new
        {
            Count = sanitized.Count,
            Payrolls = sanitized
        });
    }
}

public sealed class GetMyReimbursementsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_my_reimbursements";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get the currently signed-in employee's own expense reimbursement requests, optionally filtered by status, keyword, or year.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["status"] = StringParam("Optional status filter: Draft, Applying, Reimbursed, Revoked, or Rejected."),
            ["keyword"] = StringParam("Optional keyword matching purpose or category."),
            ["year"] = IntegerParam("Optional expense year."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var currentUserId = Actor.UserId;
        var statusRaw = ReadString(arguments, "status");
        var keyword = ReadString(arguments, "keyword");
        var year = ReadInt(arguments, "year");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.Reimbursements
            .AsNoTracking()
            .Where(r => r.SubmitterId == currentUserId);

        if (!string.IsNullOrWhiteSpace(statusRaw) &&
            Enum.TryParse<ReimbursementStatus>(statusRaw, ignoreCase: true, out var status))
        {
            query = query.Where(r => r.Status == status);
        }

        if (year.HasValue)
        {
            query = query.Where(r => r.ExpenseTime.Year == year.Value);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(r =>
                r.Purpose.Contains(keyword) ||
                r.Category.Contains(keyword));
        }

        var items = await query
            .OrderByDescending(r => r.SubmittedAt)
            .Take(limit)
            .Select(r => new
            {
                r.Id,
                ExpenseDate = r.ExpenseTime.ToString("yyyy-MM-dd"),
                SubmittedAtUtc = r.SubmittedAt.ToString("yyyy-MM-dd"),
                r.Category,
                r.Purpose,
                r.Amount,
                r.Currency,
                Status = r.Status.ToString(),
                r.Comment,
                ReviewedBy = r.ReviewedBy != null ? r.ReviewedBy.DisplayName : null,
                ReviewedAtUtc = r.ReviewedAt.HasValue ? r.ReviewedAt.Value.ToString("yyyy-MM-dd") : null
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = items.Count,
            Reimbursements = items
        });
    }
}

public sealed class GetMyWeeklyReportsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_my_weekly_reports";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get the currently signed-in employee's own weekly reports and linked project requirement hours.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword to search within your weekly report content."),
            ["limit"] = IntegerParam("Maximum number of weekly reports to return (1-20, default 8).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var currentUserId = Actor.UserId;
        var keyword = ReadString(arguments, "keyword");
        var limit = ReadLimit(arguments, 8, 20);

        var query = dbContext.WeeklyReports
            .AsNoTracking()
            .Where(w => w.UserId == currentUserId);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(w => w.Content.Contains(keyword));
        }

        var reports = await query
            .OrderByDescending(w => w.WeekStartDate)
            .Take(limit)
            .Select(w => new
            {
                w.Id,
                WeekStartDate = w.WeekStartDate.ToString("yyyy-MM-dd"),
                CreatedAtUtc = w.CreateTime.ToString("yyyy-MM-dd"),
                w.Content,
                Requirements = w.WeeklyReportRequirements.Select(r => new
                {
                    r.RequirementId,
                    RequirementTitle = r.Requirement != null ? r.Requirement.Title : null,
                    r.Hours
                }).ToList()
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = reports.Count,
            Reports = reports.Select(r => new
            {
                r.Id,
                r.WeekStartDate,
                r.CreatedAtUtc,
                Content = Truncate(r.Content, 1500),
                r.Requirements
            })
        });
    }
}

public sealed class GetMyOnboardingTasksAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_my_onboarding_tasks";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get all onboarding tasks and the currently signed-in employee's personal completion progress.",
        ObjectSchema());

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var currentUserId = Actor.UserId;
        var tasks = await dbContext.OnboardingTasks
            .AsNoTracking()
            .OrderBy(t => t.Order)
            .Select(t => new
            {
                t.Id,
                t.Order,
                t.Title,
                t.Description,
                t.StartLink,
                t.ExpectedDurationSeconds
            })
            .ToListAsync(cancellationToken);

        var userLogs = await dbContext.OnboardingTaskLogs
            .AsNoTracking()
            .Where(l => l.UserId == currentUserId)
            .ToListAsync(cancellationToken);

        var logs = userLogs
            .GroupBy(l => l.TaskId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(l => l.CompletionTime.HasValue)
                    .ThenByDescending(l => l.CompletionTime ?? l.StartTime)
                    .First());

        var items = tasks.Select(t =>
        {
            logs.TryGetValue(t.Id, out var log);
            var status = log == null
                ? "NotStarted"
                : log.CompletionTime.HasValue
                    ? "Completed"
                    : "InProgress";
            return new
            {
                t.Id,
                t.Order,
                t.Title,
                Description = Truncate(t.Description, 600),
                t.StartLink,
                ExpectedDurationMinutes = Math.Round(t.ExpectedDurationSeconds / 60.0, 1),
                Status = status,
                StartedAtUtc = log?.StartTime.ToString("yyyy-MM-dd HH:mm"),
                CompletedAtUtc = log?.CompletionTime?.ToString("yyyy-MM-dd HH:mm")
            };
        }).ToList();

        return JToken.FromObject(new
        {
            TotalTasks = items.Count,
            CompletedCount = items.Count(i => i.Status == "Completed"),
            Tasks = items
        });
    }
}

public sealed class GetMyAssetsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_my_assets";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get physical assets currently assigned to the signed-in employee.",
        ObjectSchema());

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var currentUserId = Actor.UserId;
        var assets = await dbContext.Assets
            .AsNoTracking()
            .Where(a => a.AssigneeId == currentUserId)
            .OrderBy(a => a.AssetTag)
            .Take(50)
            .Select(a => new
            {
                a.Id,
                a.AssetTag,
                a.SerialNumber,
                Status = a.Status.ToString(),
                Category = a.Model != null ? a.Model.Category.Name : null,
                Brand = a.Model != null ? a.Model.Brand : null,
                ModelName = a.Model != null ? a.Model.ModelName : null,
                Specs = a.Model != null ? a.Model.Specs : null,
                Location = a.Location != null ? a.Location.Name : null,
                CompanyEntity = a.CompanyEntity != null ? a.CompanyEntity.CompanyName : null,
                PurchaseDate = a.PurchaseDate.HasValue ? a.PurchaseDate.Value.ToString("yyyy-MM-dd") : null,
                WarrantyExpireDate = a.WarrantyExpireDate.HasValue ? a.WarrantyExpireDate.Value.ToString("yyyy-MM-dd") : null
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = assets.Count,
            Assets = assets
        });
    }
}
