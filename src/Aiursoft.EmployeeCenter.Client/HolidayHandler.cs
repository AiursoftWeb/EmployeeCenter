using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class HolidayHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "holiday";
    protected override string Description => "Manage holiday adjustments and inspect work/rest calendars.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new CalendarHandler(env),
        new ToggleHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List all configured holiday adjustments.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListHolidayAdjustmentsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (HolidayAdjustmentListResponse)result;
            output.WriteLine($"Holiday Adjustments ({CliParsingHelper.FmtInt(r.Adjustments.Count)}):");
            if (r.Adjustments.Count == 0)
            {
                output.WriteLine("  (none)");
                return;
            }

            foreach (var a in r.Adjustments)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(a.Id)} {CliParsingHelper.FmtDate(a.Date)} [{a.Type}] {a.Reason}");
            }
        }
    }

    private sealed class CalendarHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "calendar";
        protected override string Description => "Inspect effective non-working dates and adjustments in a date range.";

        private readonly Option<string> _start = new("--start") { Description = "Start date (YYYY-MM-DD).", Required = true };
        private readonly Option<string> _end = new("--end") { Description = "End date (YYYY-MM-DD).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_start, _end];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetHolidayCalendarAsync(
                CliParsingHelper.ParseUtcDateTime(context.GetValue(_start)!, "--start"),
                CliParsingHelper.ParseUtcDateTime(context.GetValue(_end)!, "--end"));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (HolidayCalendarResponse)result;
            output.WriteLine($"Calendar {CliParsingHelper.FmtDate(r.Start)} .. {CliParsingHelper.FmtDate(r.End)}:");
            output.WriteLine($"  Non-working dates ({CliParsingHelper.FmtInt(r.NonWorkingDates.Count)}): {(r.NonWorkingDates.Count == 0 ? "-" : string.Join(", ", r.NonWorkingDates))}");
            output.WriteLine($"  Manual adjustments ({CliParsingHelper.FmtInt(r.Adjustments.Count)}):");
            foreach (var a in r.Adjustments)
            {
                output.WriteLine($"    - #{CliParsingHelper.FmtInt(a.Id)} {CliParsingHelper.FmtDate(a.Date)} [{a.Type}] {a.Reason}");
            }
        }
    }

    private sealed class ToggleHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "toggle";
        protected override string Description => "Toggle a date between adjusted and natural status.";

        private readonly Option<string> _date = new("--date") { Description = "Date (YYYY-MM-DD).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_date];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ToggleHolidayDayAsync(CliParsingHelper.ParseUtcDateTime(context.GetValue(_date)!, "--date"));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (ToggleHolidayDayResponse)result;
            output.WriteLine($"{r.Date}: NonWorking={r.IsNonWorking} | Adjusted={r.IsAdjusted} | Type={r.AdjustmentType ?? "-"}");
        }
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a holiday adjustment (WorkDay or RestDay).";

        private readonly Option<string> _date = new("--date") { Description = "Date (YYYY-MM-DD).", Required = true };
        private readonly Option<string> _type = new("--type") { Description = "Holiday type: WorkDay or RestDay.", Required = true };
        private readonly Option<string> _reason = new("--reason") { Description = "Reason.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_date, _type, _reason];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateHolidayAdjustmentAsync(new SaveHolidayAdjustmentRequest
            {
                Date = CliParsingHelper.ParseUtcDateTime(context.GetValue(_date)!, "--date").Date,
                Type = context.GetValue(_type)!,
                Reason = context.GetValue(_reason)!
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var a = ((HolidayAdjustmentDetailResponse)result).Adjustment;
            output.WriteLine($"Holiday Adjustment #{CliParsingHelper.FmtInt(a.Id)} created: {CliParsingHelper.FmtDate(a.Date)} [{a.Type}] {a.Reason}");
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a holiday adjustment.";

        private readonly Option<int> _id = new("--id") { Description = "Adjustment ID.", Required = true };
        private readonly Option<string?> _date = new("--date") { Description = "Date (YYYY-MM-DD)." };
        private readonly Option<string?> _type = new("--type") { Description = "Holiday type: WorkDay or RestDay." };
        private readonly Option<string?> _reason = new("--reason") { Description = "Reason." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _date, _type, _reason];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.ListHolidayAdjustmentsAsync()).Adjustments.FirstOrDefault(a => a.Id == id)
                ?? throw new ArgumentException($"Holiday adjustment #{id} not found.");
            var parsedDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_date), "--date");
            return await client.UpdateHolidayAdjustmentAsync(id, new SaveHolidayAdjustmentRequest
            {
                Date = (parsedDate ?? existing.Date).Date,
                Type = context.GetValue(_type) ?? existing.Type,
                Reason = context.GetValue(_reason) ?? existing.Reason
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var a = ((HolidayAdjustmentDetailResponse)result).Adjustment;
            output.WriteLine($"Holiday Adjustment #{CliParsingHelper.FmtInt(a.Id)} updated: {CliParsingHelper.FmtDate(a.Date)} [{a.Type}] {a.Reason}");
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a holiday adjustment.";

        private readonly Option<int> _id = new("--id") { Description = "Adjustment ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteHolidayAdjustmentAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Holiday adjustment deleted.");
    }
}
