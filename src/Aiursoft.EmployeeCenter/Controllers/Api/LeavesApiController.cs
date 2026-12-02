using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/leaves")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class LeavesApiController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    LeaveBalanceService leaveBalanceService,
    HolidayService holidayService,
    IAuthorizationService authorizationService,
    GlobalSettingsService globalSettingsService) : ControllerBase
{
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] int? year)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var targetYear = year ?? DateTime.UtcNow.Year;
        if (targetYear is < 2000 or > 2100)
        {
            return this.InvalidInput("Year must be between 2000 and 2100.");
        }

        await leaveBalanceService.EnsureLeaveAllocationExistsAsync(user.Id, targetYear);

        var allocation = await dbContext.LeaveBalances
            .AsNoTracking()
            .FirstAsync(lb => lb.UserId == user.Id && lb.Year == targetYear);
        var remainingAnnual = await leaveBalanceService.GetRemainingAnnualLeaveAsync(user.Id, targetYear);
        var (carriedOverRemaining, currentYearRemaining) = await leaveBalanceService.GetRemainingByTypeAsync(user.Id, targetYear);
        var remainingSick = await leaveBalanceService.GetRemainingSickLeaveAsync(user.Id, targetYear);
        var annualLeavePerYearPolicy = await globalSettingsService.GetIntSettingAsync(SettingsMap.AnnualLeavePerYear);

        var history = await dbContext.LeaveApplications
            .AsNoTracking()
            .Include(l => l.User)
            .Include(l => l.ReviewedBy)
            .Where(l => l.UserId == user.Id)
            .OrderByDescending(l => l.SubmittedAt)
            .ToListAsync();

        var pendingCount = history.Count(l => l.IsPending && !l.IsWithdrawn);

        return this.Protocol(new MyLeavesResponse
        {
            Code = Code.ResultShown,
            Message = "Your leave balance and history retrieved.",
            Balance = new LeaveBalanceDto
            {
                Year = targetYear,
                AnnualLeavePerYearPolicy = annualLeavePerYearPolicy,
                AnnualLeaveAllocation = allocation.AnnualLeaveAllocation,
                CarriedOverAnnualLeave = allocation.CarriedOverAnnualLeave,
                RemainingAnnualLeave = remainingAnnual,
                CarriedOverRemaining = carriedOverRemaining,
                CurrentYearRemaining = currentYearRemaining,
                SickLeaveAllocation = allocation.SickLeaveAllocation,
                RemainingSickLeave = remainingSick
            },
            PendingCount = pendingCount,
            History = history.Select(ToDto).ToList()
        });
    }

    [HttpPost]
    public async Task<IActionResult> Apply([FromBody] ApplyLeaveRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        if (!Enum.TryParse<LeaveType>(request.LeaveType.Trim(), ignoreCase: true, out var leaveType))
        {
            var valid = string.Join(", ", Enum.GetNames<LeaveType>());
            return this.InvalidInput($"Invalid LeaveType '{request.LeaveType}'. Valid values: {valid}.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return this.InvalidInput("Reason is required.");
        }

        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;
        var today = DateTime.UtcNow.Date;
        var minDate = today.AddDays(-7);
        var maxDate = new DateTime(today.Year, 12, 31);

        if (startDate < minDate)
        {
            return this.InvalidInput("Start date cannot be more than 7 days in the past.");
        }

        if (startDate > maxDate)
        {
            return this.InvalidInput("Start date must be within the current year.");
        }

        if (endDate < startDate)
        {
            return this.InvalidInput("End date must be on or after start date.");
        }

        if (endDate > maxDate)
        {
            return this.InvalidInput("End date must be within the current year.");
        }

        var overlappingLeave = await dbContext.LeaveApplications
            .AsNoTracking()
            .Where(l => l.UserId == user.Id)
            .Where(l => l.IsPending && !l.IsWithdrawn)
            .Where(l => l.StartDate <= endDate && l.EndDate >= startDate)
            .FirstOrDefaultAsync();

        if (overlappingLeave != null)
        {
            var existingStart = overlappingLeave.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var existingEnd = overlappingLeave.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return this.InvalidInput($"You already have a pending leave application for {existingStart} to {existingEnd}. Please withdraw it before applying for an overlapping range.");
        }

        var holidays = await holidayService.GetPublicHolidaysInRangeAsync(startDate, endDate);
        var workingDays = await leaveBalanceService.CalculateWorkingDaysAsync(startDate, endDate, holidays);
        if (workingDays <= 0)
        {
            return this.InvalidInput("The selected date range contains no working days.");
        }

        var currentYear = today.Year;
        if (leaveType == LeaveType.AnnualLeave)
        {
            var remainingAnnual = await leaveBalanceService.GetRemainingAnnualLeaveAsync(user.Id, currentYear);
            if (workingDays > remainingAnnual)
            {
                return this.InvalidInput($"Not enough annual leave balance. Requested {workingDays.ToString(CultureInfo.InvariantCulture)} days, remaining {remainingAnnual.ToString(CultureInfo.InvariantCulture)} days.");
            }
        }
        else if (leaveType == LeaveType.SickLeave)
        {
            var remainingSick = await leaveBalanceService.GetRemainingSickLeaveAsync(user.Id, currentYear);
            if (workingDays > remainingSick)
            {
                return this.InvalidInput($"Not enough sick leave balance. Requested {workingDays.ToString(CultureInfo.InvariantCulture)} days, remaining {remainingSick.ToString(CultureInfo.InvariantCulture)} days.");
            }
        }

        var leaveApplication = new LeaveApplication
        {
            UserId = user.Id,
            User = user,
            LeaveType = leaveType,
            StartDate = startDate,
            EndDate = endDate,
            TotalDays = workingDays,
            Reason = request.Reason.Trim(),
            IsPending = true,
            IsApproved = false
        };

        dbContext.LeaveApplications.Add(leaveApplication);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new LeaveApplicationResponse
        {
            Code = Code.JobDone,
            Message = $"Leave application #{leaveApplication.Id} submitted.",
            Leave = ToDto(leaveApplication)
        });
    }

    [HttpPost("{id:int}/withdraw")]
    public async Task<IActionResult> Withdraw(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var leave = await dbContext.LeaveApplications
            .Include(l => l.User)
            .Include(l => l.ReviewedBy)
            .FirstOrDefaultAsync(l => l.Id == id && l.UserId == user.Id);

        if (leave == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Leave application #{id} was not found."
            });
        }

        if (leave.IsWithdrawn)
        {
            return this.InvalidInput("Leave application has already been withdrawn.");
        }

        if (DateTime.UtcNow.AddHours(24) > leave.StartDate)
        {
            return this.InvalidInput("Cannot withdraw leave that starts within 24 hours.");
        }

        leave.IsWithdrawn = true;
        leave.WithdrawnAt = DateTime.UtcNow;
        await dbContext.SaveChangesAsync();

        return this.Protocol(new LeaveApplicationResponse
        {
            Code = Code.JobDone,
            Message = $"Leave application #{leave.Id} withdrawn.",
            Leave = ToDto(leave)
        });
    }

    [HttpGet("incoming")]
    public async Task<IActionResult> Incoming([FromQuery] bool showAll = true)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var canApproveAny = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveAnyLeave)).Succeeded;
        if (!canApproveAny)
        {
            showAll = false;
        }

        var subordinateIds = showAll
            ? null
            : await GetAllSubordinatesRecursivelyAsync(user.Id);

        var pendingQuery = dbContext.LeaveApplications
            .AsNoTracking()
            .Include(l => l.User)
            .Include(l => l.ReviewedBy)
            .Where(l => l.IsPending && !l.IsWithdrawn && l.UserId != user.Id);

        if (!showAll)
        {
            pendingQuery = pendingQuery.Where(l => subordinateIds!.Contains(l.UserId));
        }

        var pending = await pendingQuery
            .OrderBy(l => l.SubmittedAt)
            .ToListAsync();

        var historyQuery = dbContext.LeaveApplications
            .AsNoTracking()
            .Include(l => l.User)
            .Include(l => l.ReviewedBy)
            .Where(l => l.ReviewedById != null);

        if (!showAll)
        {
            historyQuery = historyQuery.Where(l => l.ReviewedById == user.Id);
        }

        var history = await historyQuery
            .OrderByDescending(l => l.ReviewedAt)
            .ToListAsync();

        var now = DateTime.UtcNow;
        var startOfMonth = new DateTime(now.Year, now.Month, 1);
        var approvedThisMonth = history.Count(l => l.IsApproved && l.ReviewedAt >= startOfMonth);
        var rejectedThisMonth = history.Count(l => !l.IsApproved && l.ReviewedAt >= startOfMonth);

        var activeScopeIds = showAll
            ? (await dbContext.Users.Select(u => u.Id).ToListAsync()).ToHashSet()
            : subordinateIds!;

        var currentlyOnLeaveCount = await dbContext.LeaveApplications
            .AsNoTracking()
            .Where(l => activeScopeIds.Contains(l.UserId)
                && l.IsApproved
                && !l.IsPending
                && !l.IsWithdrawn
                && l.StartDate <= now.Date
                && l.EndDate >= now.Date)
            .CountAsync();

        return this.Protocol(new IncomingLeavesResponse
        {
            Code = Code.ResultShown,
            Message = "Incoming leave approvals retrieved.",
            ShowAll = showAll,
            CanApproveAnyLeave = canApproveAny,
            ApprovedThisMonth = approvedThisMonth,
            RejectedThisMonth = rejectedThisMonth,
            CurrentlyOnLeaveCount = currentlyOnLeaveCount,
            Pending = pending.Select(ToDto).ToList(),
            History = history.Select(ToDto).ToList()
        });
    }

    [HttpPost("{id:int}/review")]
    public async Task<IActionResult> Review(int id, [FromBody] ReviewLeaveRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var leave = await dbContext.LeaveApplications
            .Include(l => l.User)
            .Include(l => l.ReviewedBy)
            .FirstOrDefaultAsync(l => l.Id == id);

        if (leave == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Leave application #{id} was not found."
            });
        }

        if (leave.UserId == user.Id)
        {
            return this.InvalidInput("You cannot approve or reject your own leave application.");
        }

        var canApproveAny = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveAnyLeave)).Succeeded;
        var isInManagementChain = false;
        if (!canApproveAny)
        {
            var subordinateIds = await GetAllSubordinatesRecursivelyAsync(user.Id);
            isInManagementChain = subordinateIds.Contains(leave.UserId);
        }

        if (!canApproveAny && !isInManagementChain)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to review this leave application."
            });
        }

        if (!leave.IsPending || leave.IsWithdrawn)
        {
            return this.InvalidInput("Leave application is not pending or has been withdrawn.");
        }

        leave.IsPending = false;
        leave.IsApproved = request.Approved;
        leave.ReviewedAt = DateTime.UtcNow;
        leave.ReviewedById = user.Id;
        leave.ReviewedBy = user;

        await dbContext.SaveChangesAsync();

        return this.Protocol(new LeaveApplicationResponse
        {
            Code = Code.JobDone,
            Message = request.Approved
                ? $"Leave application #{leave.Id} approved."
                : $"Leave application #{leave.Id} rejected.",
            Leave = ToDto(leave)
        });
    }

    [HttpGet("team-calendar")]
    public async Task<IActionResult> TeamCalendar([FromQuery] string? searchUserId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var canApproveAny = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveAnyLeave)).Succeeded;
        if (!string.IsNullOrWhiteSpace(searchUserId) && !canApproveAny)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to search another user's leave calendar."
            });
        }

        var teamUserIds = new HashSet<string>(StringComparer.Ordinal) { user.Id };

        if (!string.IsNullOrEmpty(user.ManagerId))
        {
            teamUserIds.Add(user.ManagerId);
            var peerIds = await dbContext.Users
                .AsNoTracking()
                .Where(u => u.ManagerId == user.ManagerId && u.Id != user.Id)
                .Select(u => u.Id)
                .ToListAsync();
            foreach (var peerId in peerIds)
            {
                teamUserIds.Add(peerId);
            }
        }

        var directReportIds = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.ManagerId == user.Id)
            .Select(u => u.Id)
            .ToListAsync();
        foreach (var reportId in directReportIds)
        {
            teamUserIds.Add(reportId);
        }

        var teamLeaves = await dbContext.LeaveApplications
            .AsNoTracking()
            .Include(l => l.User)
            .Include(l => l.ReviewedBy)
            .Where(l => teamUserIds.Contains(l.UserId) && l.IsApproved && !l.IsPending && !l.IsWithdrawn)
            .OrderBy(l => l.StartDate)
            .ToListAsync();

        var searchedLeaves = new List<LeaveApplication>();
        if (canApproveAny && !string.IsNullOrWhiteSpace(searchUserId))
        {
            var targetId = searchUserId.Trim();
            var targetExists = await dbContext.Users.AsNoTracking().AnyAsync(u => u.Id == targetId);
            if (!targetExists)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"User '{targetId}' was not found."
                });
            }

            var oneYearAgo = DateTime.UtcNow.Date.AddDays(-365);
            var oneYearLater = DateTime.UtcNow.Date.AddDays(365);
            searchedLeaves = await dbContext.LeaveApplications
                .AsNoTracking()
                .Include(l => l.User)
                .Include(l => l.ReviewedBy)
                .Where(l => l.UserId == targetId && l.StartDate >= oneYearAgo && l.StartDate <= oneYearLater)
                .OrderByDescending(l => l.StartDate)
                .ToListAsync();
        }

        return this.Protocol(new TeamCalendarResponse
        {
            Code = Code.ResultShown,
            Message = "Team leave calendar retrieved.",
            TeamLeaves = teamLeaves.Select(ToDto).ToList(),
            SearchedUserLeaves = searchedLeaves.Select(ToDto).ToList()
        });
    }

    [HttpGet("holidays")]
    public async Task<IActionResult> Holidays([FromQuery] DateTime? start, [FromQuery] DateTime? end)
    {
        var year = DateTime.UtcNow.Year;
        var startDate = (start ?? new DateTime(year, 1, 1)).Date;
        var endDate = (end ?? new DateTime(year, 12, 31)).Date;

        if (endDate < startDate)
        {
            return this.InvalidInput("End date must be on or after start date.");
        }

        if ((endDate - startDate).TotalDays > 732)
        {
            return this.InvalidInput("Date range cannot exceed 732 days.");
        }

        var holidays = await holidayService.GetPublicHolidaysInRangeAsync(startDate, endDate);
        var formatted = holidays
            .OrderBy(d => d)
            .Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .ToList();

        return this.Protocol(new HolidaysResponse
        {
            Code = Code.ResultShown,
            Message = "Public holidays retrieved.",
            StartDate = startDate,
            EndDate = endDate,
            Holidays = formatted
        });
    }

    private async Task<HashSet<string>> GetAllSubordinatesRecursivelyAsync(string userId)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(userId);

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            var directReports = await dbContext.Users
                .AsNoTracking()
                .Where(u => u.ManagerId == currentId)
                .Select(u => u.Id)
                .ToListAsync();

            foreach (var reportId in directReports)
            {
                if (result.Add(reportId))
                {
                    queue.Enqueue(reportId);
                }
            }
        }

        return result;
    }

    private static string ResolveStatus(LeaveApplication leave)
    {
        if (leave.IsWithdrawn) return "Withdrawn";
        if (leave.IsPending) return "Pending";
        return leave.IsApproved ? "Approved" : "Rejected";
    }

    private static LeaveApplicationDto ToDto(LeaveApplication leave) => new()
    {
        Id = leave.Id,
        UserId = leave.UserId,
        UserName = leave.User.UserName,
        UserDisplayName = leave.User.DisplayName,
        LeaveType = leave.LeaveType.ToString(),
        StartDate = leave.StartDate,
        EndDate = leave.EndDate,
        TotalDays = leave.TotalDays,
        Reason = leave.Reason,
        Status = ResolveStatus(leave),
        IsPending = leave.IsPending,
        IsApproved = leave.IsApproved,
        IsWithdrawn = leave.IsWithdrawn,
        SubmittedAt = leave.SubmittedAt,
        ReviewedAt = leave.ReviewedAt,
        WithdrawnAt = leave.WithdrawnAt,
        ReviewedById = leave.ReviewedById,
        ReviewedByDisplayName = leave.ReviewedBy?.DisplayName
    };
}
