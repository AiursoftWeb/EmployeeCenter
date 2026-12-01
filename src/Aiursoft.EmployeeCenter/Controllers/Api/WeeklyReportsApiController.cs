using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/weekly-reports")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class WeeklyReportsApiController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? userId,
        [FromQuery] int take = 20,
        [FromQuery] DateTime? beforeWeek = null,
        [FromQuery] DateTime? beforeCreate = null)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var clampedTake = Math.Clamp(take, 1, 100);
        var query = dbContext.WeeklyReports
            .AsNoTracking()
            .Include(r => r.User)
            .Include(r => r.WeeklyReportRequirements)
            .ThenInclude(wr => wr.Requirement)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(userId))
        {
            var targetId = userId.Trim();
            query = query.Where(r => r.UserId == targetId);
        }

        if (beforeWeek.HasValue && beforeCreate.HasValue)
        {
            var bw = DateTime.SpecifyKind(beforeWeek.Value, DateTimeKind.Utc);
            var bc = DateTime.SpecifyKind(beforeCreate.Value, DateTimeKind.Utc);
            query = query.Where(r =>
                r.WeekStartDate < bw ||
                (r.WeekStartDate == bw && r.CreateTime < bc));
        }
        else if (beforeWeek.HasValue)
        {
            var bw = DateTime.SpecifyKind(beforeWeek.Value, DateTimeKind.Utc);
            query = query.Where(r => r.WeekStartDate < bw);
        }

        var reports = await query
            .OrderByDescending(r => r.WeekStartDate)
            .ThenByDescending(r => r.CreateTime)
            .Take(clampedTake)
            .ToListAsync();

        var thisWeekStart = AlignToSunday(DateTime.UtcNow);
        var existingWeeks = await LoadExistingWeeksAsync(currentUser.Id, thisWeekStart);

        var missingWeeksCount = 0;
        for (var i = 0; i < 4; i++)
        {
            if (!existingWeeks.Contains(thisWeekStart.AddDays(-i * 7)))
            {
                missingWeeksCount++;
            }
        }

        var forceProjectAssociation = await IsForceProjectAssociationEnabledAsync();

        return this.Protocol(new ListWeeklyReportsResponse
        {
            Code = Code.ResultShown,
            Message = "Weekly reports retrieved.",
            MissingWeeksCount = missingWeeksCount,
            CurrentWeekSubmitted = existingWeeks.Contains(thisWeekStart),
            ForceProjectAssociation = forceProjectAssociation,
            Reports = reports.Select(ToDto).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var report = await dbContext.WeeklyReports
            .AsNoTracking()
            .Include(r => r.User)
            .Include(r => r.WeeklyReportRequirements)
            .ThenInclude(wr => wr.Requirement)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (report == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Weekly report #{id} was not found."
            });
        }

        return this.Protocol(new WeeklyReportResponse
        {
            Code = Code.ResultShown,
            Message = "Weekly report retrieved.",
            Appended = false,
            Report = ToDto(report)
        });
    }

    [HttpGet("available-weeks")]
    public async Task<IActionResult> AvailableWeeks([FromQuery] string? userId)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var canManageAnyone = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAnyoneWeeklyReport)).Succeeded;
        var targetUserId = currentUser.Id;
        if (!string.IsNullOrWhiteSpace(userId) && !string.Equals(userId.Trim(), currentUser.Id, StringComparison.Ordinal))
        {
            if (!canManageAnyone)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.Unauthorized,
                    Message = "You do not have permission to inspect another user's available weeks."
                });
            }

            targetUserId = userId.Trim();
            var exists = await dbContext.Users.AsNoTracking().AnyAsync(u => u.Id == targetUserId);
            if (!exists)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"User '{targetUserId}' was not found."
                });
            }
        }

        var thisWeekStart = AlignToSunday(DateTime.UtcNow);
        var existingWeeks = await LoadExistingWeeksAsync(targetUserId, thisWeekStart);

        var weeks = new List<AvailableWeekDto>(50);
        for (var i = 0; i < 50; i++)
        {
            var weekStart = thisWeekStart.AddDays(-i * 7);
            var alreadySubmitted = existingWeeks.Contains(weekStart);
            if (canManageAnyone || !alreadySubmitted || weekStart == thisWeekStart)
            {
                weeks.Add(new AvailableWeekDto
                {
                    WeekStartDate = weekStart,
                    WeekEndDate = weekStart.AddDays(6),
                    AlreadySubmitted = alreadySubmitted
                });
            }
        }

        return this.Protocol(new AvailableWeeksResponse
        {
            Code = Code.ResultShown,
            Message = "Available weeks retrieved.",
            UserId = targetUserId,
            Weeks = weeks
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateWeeklyReportRequest request)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        if (string.IsNullOrWhiteSpace(request.Content))
        {
            return this.InvalidInput("Weekly report content is required.");
        }

        var canCreate = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanCreateWeeklyReport)).Succeeded;
        var canManageAnyone = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAnyoneWeeklyReport)).Succeeded;

        string targetUserId;
        if (!string.IsNullOrWhiteSpace(request.OnBehalfOfUserId) &&
            !string.Equals(request.OnBehalfOfUserId.Trim(), currentUser.Id, StringComparison.Ordinal))
        {
            if (!canManageAnyone)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.Unauthorized,
                    Message = "You do not have permission to submit a weekly report on behalf of another user."
                });
            }

            targetUserId = request.OnBehalfOfUserId.Trim();
            var targetExists = await dbContext.Users.AsNoTracking().AnyAsync(u => u.Id == targetUserId);
            if (!targetExists)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"Target user '{targetUserId}' was not found."
                });
            }
        }
        else if (canCreate || canManageAnyone)
        {
            targetUserId = currentUser.Id;
        }
        else
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to create weekly reports."
            });
        }

        var requirementsError = await ValidateRequirementsAsync(request.Requirements);
        if (requirementsError != null)
        {
            return this.InvalidInput(requirementsError);
        }

        var thisWeekStart = AlignToSunday(DateTime.UtcNow);
        var targetWeek = AlignToSunday(request.WeekStartDate ?? thisWeekStart);
        var minAllowedWeek = thisWeekStart.AddDays(-50 * 7);

        if (targetWeek < minAllowedWeek || targetWeek > thisWeekStart)
        {
            return this.InvalidInput("WeekStartDate must be within the last 50 weeks and not in the future.");
        }

        var trimmedContent = request.Content.Trim();
        var validRequirements = request.Requirements.Where(r => r.Hours > 0).ToList();

        var existing = await dbContext.WeeklyReports
            .Include(r => r.WeeklyReportRequirements)
            .FirstOrDefaultAsync(r =>
                r.UserId == targetUserId &&
                (r.WeekStartDate == targetWeek ||
                 (r.WeekStartDate == DateTime.MinValue && r.CreateTime >= targetWeek && r.CreateTime < targetWeek.AddDays(7))));

        int reportId;
        bool appended;
        if (existing != null)
        {
            existing.Content += "\r\n\r\n" + trimmedContent;
            existing.WeekStartDate = targetWeek;
            foreach (var req in validRequirements)
            {
                dbContext.WeeklyReportRequirements.Add(new WeeklyReportRequirement
                {
                    WeeklyReportId = existing.Id,
                    RequirementId = req.RequirementId,
                    Hours = req.Hours
                });
            }

            await dbContext.SaveChangesAsync();
            reportId = existing.Id;
            appended = true;
        }
        else
        {
            var report = new WeeklyReport
            {
                UserId = targetUserId,
                Content = trimmedContent,
                CreateTime = DateTime.UtcNow,
                WeekStartDate = targetWeek
            };

            dbContext.WeeklyReports.Add(report);
            await dbContext.SaveChangesAsync();

            foreach (var req in validRequirements)
            {
                dbContext.WeeklyReportRequirements.Add(new WeeklyReportRequirement
                {
                    WeeklyReportId = report.Id,
                    RequirementId = req.RequirementId,
                    Hours = req.Hours
                });
            }

            if (validRequirements.Count > 0)
            {
                await dbContext.SaveChangesAsync();
            }

            reportId = report.Id;
            appended = false;
        }

        var saved = await dbContext.WeeklyReports
            .AsNoTracking()
            .Include(r => r.User)
            .Include(r => r.WeeklyReportRequirements)
            .ThenInclude(wr => wr.Requirement)
            .FirstAsync(r => r.Id == reportId);

        return this.Protocol(new WeeklyReportResponse
        {
            Code = Code.JobDone,
            Message = appended
                ? $"Appended to existing weekly report #{saved.Id}."
                : $"Weekly report #{saved.Id} created.",
            Appended = appended,
            Report = ToDto(saved)
        });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateWeeklyReportRequest request)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        if (string.IsNullOrWhiteSpace(request.Content))
        {
            return this.InvalidInput("Weekly report content is required.");
        }

        var report = await dbContext.WeeklyReports
            .Include(r => r.WeeklyReportRequirements)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (report == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Weekly report #{id} was not found."
            });
        }

        var canManageAnyone = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAnyoneWeeklyReport)).Succeeded;
        if (report.UserId != currentUser.Id && !canManageAnyone)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to edit this weekly report."
            });
        }

        if (!canManageAnyone && report.CreateTime < DateTime.UtcNow.AddDays(-28))
        {
            return this.InvalidInput("You can only edit reports published within 4 weeks (28 days).");
        }

        var requirementsError = await ValidateRequirementsAsync(request.Requirements);
        if (requirementsError != null)
        {
            return this.InvalidInput(requirementsError);
        }

        report.Content = request.Content.Trim();
        dbContext.WeeklyReportRequirements.RemoveRange(report.WeeklyReportRequirements);
        foreach (var req in request.Requirements.Where(r => r.Hours > 0))
        {
            dbContext.WeeklyReportRequirements.Add(new WeeklyReportRequirement
            {
                WeeklyReportId = report.Id,
                RequirementId = req.RequirementId,
                Hours = req.Hours
            });
        }

        await dbContext.SaveChangesAsync();

        var updated = await dbContext.WeeklyReports
            .AsNoTracking()
            .Include(r => r.User)
            .Include(r => r.WeeklyReportRequirements)
            .ThenInclude(wr => wr.Requirement)
            .FirstAsync(r => r.Id == id);

        return this.Protocol(new WeeklyReportResponse
        {
            Code = Code.JobDone,
            Message = $"Weekly report #{updated.Id} updated.",
            Appended = false,
            Report = ToDto(updated)
        });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var report = await dbContext.WeeklyReports.FirstOrDefaultAsync(r => r.Id == id);
        if (report == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Weekly report #{id} was not found."
            });
        }

        var canManageAnyone = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAnyoneWeeklyReport)).Succeeded;
        if (report.UserId != currentUser.Id && !canManageAnyone)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to delete this weekly report."
            });
        }

        dbContext.WeeklyReports.Remove(report);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Weekly report #{id} deleted."
        });
    }

    [HttpGet("notepad")]
    public async Task<IActionResult> GetNotepad()
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var notepad = await dbContext.Notepads
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.UserId == currentUser.Id);

        return this.Protocol(new NotepadResponse
        {
            Code = Code.ResultShown,
            Message = "Personal notepad retrieved.",
            Content = notepad?.Content ?? string.Empty,
            UpdateTime = notepad?.UpdateTime
        });
    }

    [HttpPut("notepad")]
    public async Task<IActionResult> SaveNotepad([FromBody] SaveNotepadRequest request)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "Authenticated user not found."
            });
        }

        var notepad = await dbContext.Notepads.FirstOrDefaultAsync(n => n.UserId == currentUser.Id);
        if (notepad == null)
        {
            notepad = new Notepad
            {
                UserId = currentUser.Id,
                Content = request.Content,
                UpdateTime = DateTime.UtcNow
            };
            dbContext.Notepads.Add(notepad);
        }
        else
        {
            notepad.Content = request.Content;
            notepad.UpdateTime = DateTime.UtcNow;
        }

        await dbContext.SaveChangesAsync();

        return this.Protocol(new NotepadResponse
        {
            Code = Code.JobDone,
            Message = "Personal notepad saved.",
            Content = notepad.Content,
            UpdateTime = notepad.UpdateTime
        });
    }

    private async Task<bool> IsForceProjectAssociationEnabledAsync()
    {
        var value = await dbContext.GlobalSettings
            .AsNoTracking()
            .Where(s => s.Key == SettingsMap.ForceProjectAssociation)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        return string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> ValidateRequirementsAsync(List<WeeklyReportRequirementInput> requirements)
    {
        var positive = requirements.Where(r => r.Hours > 0).ToList();
        if (await IsForceProjectAssociationEnabledAsync() && positive.Count == 0)
        {
            return "Project association is required by global settings. Provide at least one requirement with positive hours.";
        }

        if (positive.Count > 0)
        {
            var reqIds = positive.Select(r => r.RequirementId).Distinct().ToList();
            var existingIds = await dbContext.Requirements
                .AsNoTracking()
                .Where(r => reqIds.Contains(r.Id))
                .Select(r => r.Id)
                .ToListAsync();
            var missing = reqIds.Except(existingIds).ToList();
            if (missing.Count > 0)
            {
                return $"Unknown requirement ID(s): {string.Join(", ", missing)}.";
            }
        }

        return null;
    }

    private async Task<HashSet<DateTime>> LoadExistingWeeksAsync(string userId, DateTime thisWeekStart)
    {
        var cutoff = thisWeekStart.AddDays(-49 * 7);
        var userReports = await dbContext.WeeklyReports
            .AsNoTracking()
            .Where(r => r.UserId == userId && (r.WeekStartDate >= cutoff || r.CreateTime >= cutoff))
            .Select(r => new { r.WeekStartDate, r.CreateTime })
            .ToListAsync();

        return userReports
            .Select(r => r.WeekStartDate != DateTime.MinValue
                ? r.WeekStartDate.Date
                : AlignToSunday(r.CreateTime))
            .ToHashSet();
    }

    private static DateTime AlignToSunday(DateTime date) =>
        date.AddDays(-(int)date.DayOfWeek).Date;

    private static WeeklyReportDto ToDto(WeeklyReport report)
    {
        var weekStart = report.WeekStartDate != DateTime.MinValue
            ? report.WeekStartDate.Date
            : AlignToSunday(report.CreateTime);

        return new WeeklyReportDto
        {
            Id = report.Id,
            UserId = report.UserId,
            UserName = report.User.UserName,
            UserDisplayName = report.User.DisplayName,
            Content = report.Content,
            WeekStartDate = weekStart,
            WeekEndDate = weekStart.AddDays(6),
            CreateTime = report.CreateTime,
            Requirements = report.WeeklyReportRequirements
                .Select(wr => new WeeklyReportRequirementDto
                {
                    RequirementId = wr.RequirementId,
                    RequirementTitle = wr.Requirement?.Title,
                    Hours = wr.Hours
                })
                .ToList()
        };
    }
}
