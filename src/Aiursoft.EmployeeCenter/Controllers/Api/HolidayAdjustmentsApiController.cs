using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/holiday-adjustments")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageGlobalSettings)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class HolidayAdjustmentsApiController(
    EmployeeCenterDbContext context,
    HolidayService holidayService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var items = await context.AdjustedHolidays
            .AsNoTracking()
            .OrderByDescending(h => h.Date)
            .ToListAsync();

        return this.Protocol(new HolidayAdjustmentListResponse
        {
            Code = Code.ResultShown,
            Message = "Holiday adjustments retrieved.",
            Adjustments = items.Select(MapAdjustment).ToList()
        });
    }

    [HttpGet("calendar")]
    public async Task<IActionResult> Calendar([FromQuery] DateTime start, [FromQuery] DateTime end)
    {
        var startDate = start.Date;
        var endDate = end.Date;
        if (endDate < startDate || (endDate - startDate).TotalDays > 366)
        {
            return this.InvalidInput("End date must be on or after start date and within 366 days.");
        }

        var holidays = await holidayService.GetPublicHolidaysInRangeAsync(startDate, endDate);
        var adjustments = await context.AdjustedHolidays
            .AsNoTracking()
            .Where(a => a.Date >= startDate && a.Date <= endDate)
            .OrderBy(a => a.Date)
            .ToListAsync();

        return this.Protocol(new HolidayCalendarResponse
        {
            Code = Code.ResultShown,
            Message = "Holiday calendar retrieved.",
            Start = startDate,
            End = endDate,
            NonWorkingDates = holidays
                .OrderBy(h => h)
                .Select(h => h.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                .ToList(),
            Adjustments = adjustments.Select(MapAdjustment).ToList()
        });
    }

    [HttpPost("toggle")]
    public async Task<IActionResult> Toggle([FromBody] ToggleHolidayDayRequest request)
    {
        var targetDate = request.Date.Date;
        var existing = await context.AdjustedHolidays
            .FirstOrDefaultAsync(a => a.Date.Date == targetDate);

        if (existing != null)
        {
            context.AdjustedHolidays.Remove(existing);
            await context.SaveChangesAsync();

            var isNaturalHoliday = await holidayService.IsPublicHolidayAsync(targetDate);
            return this.Protocol(new ToggleHolidayDayResponse
            {
                Code = Code.JobDone,
                Message = "Holiday adjustment reverted to natural calendar status.",
                Date = targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                IsNonWorking = isNaturalHoliday,
                IsAdjusted = false,
                AdjustmentType = null
            });
        }

        var isNaturallyNonWorking = await holidayService.IsPublicHolidayAsync(targetDate);
        var newType = isNaturallyNonWorking ? HolidayType.WorkDay : HolidayType.RestDay;
        var reason = isNaturallyNonWorking
            ? "Compensatory work day (调休上班)"
            : "Holiday adjustment (调休放假)";

        context.AdjustedHolidays.Add(new AdjustedHoliday
        {
            Date = targetDate,
            Type = newType,
            Reason = reason
        });
        await context.SaveChangesAsync();

        return this.Protocol(new ToggleHolidayDayResponse
        {
            Code = Code.JobDone,
            Message = "Holiday adjustment created.",
            Date = targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IsNonWorking = newType == HolidayType.RestDay,
            IsAdjusted = true,
            AdjustmentType = newType.ToString()
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveHolidayAdjustmentRequest request)
    {
        if (!Enum.TryParse<HolidayType>(request.Type.Trim(), ignoreCase: true, out var holidayType))
        {
            return this.InvalidInput($"Invalid holiday type '{request.Type}'. Valid values: {string.Join(", ", Enum.GetNames<HolidayType>())}.");
        }

        var targetDate = request.Date.Date;
        if (await context.AdjustedHolidays.AnyAsync(a => a.Date.Date == targetDate))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A holiday adjustment already exists for {targetDate:yyyy-MM-dd}."
            });
        }

        var item = new AdjustedHoliday
        {
            Date = targetDate,
            Type = holidayType,
            Reason = request.Reason.Trim()
        };

        context.AdjustedHolidays.Add(item);
        await context.SaveChangesAsync();

        return this.Protocol(new HolidayAdjustmentDetailResponse
        {
            Code = Code.JobDone,
            Message = "Holiday adjustment created.",
            Adjustment = MapAdjustment(item)
        });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] SaveHolidayAdjustmentRequest request)
    {
        var item = await context.AdjustedHolidays.FindAsync(id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Holiday adjustment #{id} not found." });
        }

        if (!Enum.TryParse<HolidayType>(request.Type.Trim(), ignoreCase: true, out var holidayType))
        {
            return this.InvalidInput($"Invalid holiday type '{request.Type}'. Valid values: {string.Join(", ", Enum.GetNames<HolidayType>())}.");
        }

        var targetDate = request.Date.Date;
        if (await context.AdjustedHolidays.AnyAsync(a => a.Id != id && a.Date.Date == targetDate))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Another holiday adjustment already exists for {targetDate:yyyy-MM-dd}."
            });
        }

        item.Date = targetDate;
        item.Type = holidayType;
        item.Reason = request.Reason.Trim();
        await context.SaveChangesAsync();

        return this.Protocol(new HolidayAdjustmentDetailResponse
        {
            Code = Code.JobDone,
            Message = "Holiday adjustment updated.",
            Adjustment = MapAdjustment(item)
        });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var item = await context.AdjustedHolidays.FindAsync(id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Holiday adjustment #{id} not found." });
        }

        context.AdjustedHolidays.Remove(item);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Holiday adjustment deleted." });
    }

    private static HolidayAdjustmentDto MapAdjustment(AdjustedHoliday item) => new()
    {
        Id = item.Id,
        Date = item.Date.Date,
        Type = item.Type.ToString(),
        Reason = item.Reason
    };
}
