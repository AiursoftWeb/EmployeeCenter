using System.CommandLine;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class LeaveHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "leave";
    protected override string Description => "View leave balances, apply/withdraw leave, approve subordinate leave, and inspect team calendars and holidays.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new MineHandler(env),
        new ApplyHandler(env),
        new WithdrawHandler(env),
        new IncomingHandler(env),
        new ReviewHandler(env),
        new TeamCalendarHandler(env),
        new HolidaysHandler(env)
    ];

    private sealed class MineHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "mine";
        protected override string Description => "View your leave balance and leave application history.";

        private readonly Option<int?> _year = new("--year") { Description = "Optional calendar year (defaults to current UTC year)." };

        protected override IEnumerable<Option> CommandOptions() => [_year];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetMyLeavesAsync(context.GetValue(_year));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (MyLeavesResponse)result;
            var b = response.Balance;
            output.WriteLine($"Year: {CliParsingHelper.FmtInt(b.Year)} | Pending requests: {CliParsingHelper.FmtInt(response.PendingCount)}");
            output.WriteLine(
                $"Annual Leave: {CliParsingHelper.FmtDecimal(b.RemainingAnnualLeave)} remaining (Carried: {CliParsingHelper.FmtDecimal(b.CarriedOverRemaining)}, Current: {CliParsingHelper.FmtDecimal(b.CurrentYearRemaining)}, Allocated: {CliParsingHelper.FmtDecimal(b.AnnualLeaveAllocation)})");
            output.WriteLine(
                $"Sick Leave:   {CliParsingHelper.FmtDecimal(b.RemainingSickLeave)} remaining (Allocated: {CliParsingHelper.FmtDecimal(b.SickLeaveAllocation)})");

            if (response.History.Count == 0)
            {
                output.WriteLine("No leave applications found.");
                return;
            }

            output.WriteLine("History:");
            foreach (var leave in response.History)
            {
                WriteLeaveLine(output, leave);
            }
        }
    }

    private sealed class ApplyHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "apply";
        protected override string Description => "Submit a new leave application.";

        private readonly Option<string> _type = new("--type")
        {
            Description = "Leave type: AnnualLeave or SickLeave (default AnnualLeave).",
            DefaultValueFactory = _ => "AnnualLeave"
        };
        private readonly Option<string> _start = new("--start") { Description = "Start date (YYYY-MM-DD).", Required = true };
        private readonly Option<string> _end = new("--end") { Description = "End date (YYYY-MM-DD).", Required = true };
        private readonly Option<string> _reason = new("--reason") { Description = "Reason for leave.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_type, _start, _end, _reason];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ApplyLeaveAsync(new ApplyLeaveRequest
            {
                LeaveType = context.GetValue(_type)!,
                StartDate = CliParsingHelper.ParseUtcDateTime(context.GetValue(_start)!, "--start"),
                EndDate = CliParsingHelper.ParseUtcDateTime(context.GetValue(_end)!, "--end"),
                Reason = context.GetValue(_reason)!
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (LeaveApplicationResponse)result;
            output.WriteLine(response.Message ?? "Leave submitted.");
            WriteLeaveLine(output, response.Leave);
        }
    }

    private sealed class WithdrawHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "withdraw";
        protected override string Description => "Withdraw one of your own leave applications (must be >24 hours before start).";

        private readonly Option<int> _id = new("--id") { Description = "Leave application ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.WithdrawLeaveAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (LeaveApplicationResponse)result;
            output.WriteLine(response.Message ?? "Leave withdrawn.");
            WriteLeaveLine(output, response.Leave);
        }
    }

    private sealed class IncomingHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "incoming";
        protected override string Description => "List pending leave approvals and approval history for your subordinates (or all employees with CanApproveAnyLeave).";

        private readonly Option<bool> _subordinatesOnly = new("--subordinates-only")
        {
            Description = "Restrict to your reporting tree even if you hold CanApproveAnyLeave."
        };

        protected override IEnumerable<Option> CommandOptions() => [_subordinatesOnly];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetIncomingLeavesAsync(showAll: !context.GetValue(_subordinatesOnly));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (IncomingLeavesResponse)result;
            output.WriteLine(
                $"Scope: {(response.ShowAll ? "All" : "Subordinates")} | Approved this month: {CliParsingHelper.FmtInt(response.ApprovedThisMonth)} | Rejected this month: {CliParsingHelper.FmtInt(response.RejectedThisMonth)} | Currently on leave: {CliParsingHelper.FmtInt(response.CurrentlyOnLeaveCount)}");
            output.WriteLine($"== Pending ({CliParsingHelper.FmtInt(response.Pending.Count)}) ==");
            foreach (var leave in response.Pending)
            {
                WriteLeaveLine(output, leave);
            }

            output.WriteLine($"== History ({CliParsingHelper.FmtInt(response.History.Count)}) ==");
            foreach (var leave in response.History)
            {
                WriteLeaveLine(output, leave);
            }
        }
    }

    private sealed class ReviewHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "review";
        protected override string Description => "Approve or reject a pending leave application.";

        private readonly Option<int> _id = new("--id") { Description = "Leave application ID.", Required = true };
        private readonly Option<bool> _approve = new("--approve") { Description = "Approve the leave application." };
        private readonly Option<bool> _reject = new("--reject") { Description = "Reject the leave application." };

        protected override IEnumerable<Option> CommandOptions() => [_id, _approve, _reject];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var approve = context.GetValue(_approve);
            var reject = context.GetValue(_reject);
            if (approve == reject)
            {
                throw new ArgumentException("Specify exactly one of --approve or --reject.");
            }

            return await client.ReviewLeaveAsync(context.GetValue(_id), approved: approve);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (LeaveApplicationResponse)result;
            output.WriteLine(response.Message ?? "Leave reviewed.");
            WriteLeaveLine(output, response.Leave);
        }
    }

    private sealed class TeamCalendarHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "team-calendar";
        protected override string Description => "View approved leaves for your reporting team (and optionally search any user if you hold CanApproveAnyLeave).";

        private readonly Option<string?> _searchUserId = new("--search-user-id")
        {
            Description = "Optional user ID to inspect (requires CanApproveAnyLeave)."
        };

        protected override IEnumerable<Option> CommandOptions() => [_searchUserId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetTeamCalendarAsync(context.GetValue(_searchUserId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (TeamCalendarResponse)result;
            output.WriteLine($"== Team Leaves ({CliParsingHelper.FmtInt(response.TeamLeaves.Count)}) ==");
            foreach (var leave in response.TeamLeaves)
            {
                WriteLeaveLine(output, leave);
            }

            if (response.SearchedUserLeaves.Count > 0)
            {
                output.WriteLine($"== Searched User Leaves ({CliParsingHelper.FmtInt(response.SearchedUserLeaves.Count)}) ==");
                foreach (var leave in response.SearchedUserLeaves)
                {
                    WriteLeaveLine(output, leave);
                }
            }
        }
    }

    private sealed class HolidaysHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "holidays";
        protected override string Description => "List public holidays within a date range.";

        private readonly Option<string?> _start = new("--start") { Description = "Start date (YYYY-MM-DD, defaults to Jan 1 current year)." };
        private readonly Option<string?> _end = new("--end") { Description = "End date (YYYY-MM-DD, defaults to Dec 31 current year)." };

        protected override IEnumerable<Option> CommandOptions() => [_start, _end];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetHolidaysAsync(
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_start), "--start"),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_end), "--end"));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (HolidaysResponse)result;
            output.WriteLine(
                $"Holidays ({CliParsingHelper.FmtDate(response.StartDate)} .. {CliParsingHelper.FmtDate(response.EndDate)}): {CliParsingHelper.FmtInt(response.Holidays.Count)}");
            foreach (var day in response.Holidays)
            {
                output.WriteLine($"  - {day}");
            }
        }
    }

    private static void WriteLeaveLine(TextWriter output, LeaveApplicationDto leave)
    {
        var reviewer = string.IsNullOrWhiteSpace(leave.ReviewedByDisplayName)
            ? string.Empty
            : $" | Reviewed by: {leave.ReviewedByDisplayName}";
        output.WriteLine(
            $"#{CliParsingHelper.FmtInt(leave.Id)}  [{leave.Status}] {leave.LeaveType} | {leave.UserDisplayName ?? leave.UserId} | {CliParsingHelper.FmtDate(leave.StartDate)}..{CliParsingHelper.FmtDate(leave.EndDate)} ({CliParsingHelper.FmtDecimal(leave.TotalDays)}d) | {leave.Reason}{reviewer}");
    }
}
