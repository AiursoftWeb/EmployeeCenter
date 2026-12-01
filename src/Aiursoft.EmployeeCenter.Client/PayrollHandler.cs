using System.CommandLine;
using System.Text;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class PayrollHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "payroll";
    protected override string Description => "View your own payrolls or manage and export employee payrolls.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new MineHandler(env),
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new ExportHandler(env)
    ];

    private sealed class MineHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "mine";
        protected override string Description => "List your own payroll records.";

        private readonly Option<int?> _year = new("--year") { Description = "Filter by year (e.g. 2026)." };
        private readonly Option<int?> _month = new("--month") { Description = "Filter by month (1-12; requires --year)." };

        protected override IEnumerable<Option> CommandOptions() => [_year, _month];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListMyPayrollsAsync(context.GetValue(_year), context.GetValue(_month));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WritePayrollList(output, (ListPayrollsResponse)result);
    }

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List payroll records across employees (requires CanManagePayroll).";

        private readonly Option<string?> _user = new("--user") { Description = "Filter by employee user ID." };
        private readonly Option<int?> _year = new("--year") { Description = "Filter by year (e.g. 2026)." };
        private readonly Option<int?> _month = new("--month") { Description = "Filter by month (1-12; requires --year)." };

        protected override IEnumerable<Option> CommandOptions() => [_user, _year, _month];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListPayrollsAsync(context.GetValue(_user), context.GetValue(_year), context.GetValue(_month));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WritePayrollList(output, (ListPayrollsResponse)result);
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of a payroll record (owner or CanManagePayroll).";

        private readonly Option<int> _id = new("--id") { Description = "Payroll ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetPayrollAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WritePayrollDetail(output, ((PayrollResponse)result).Payroll);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Issue a new payroll record for an employee (requires CanManagePayroll).";

        private readonly Option<string> _user = new("--user") { Description = "Employee user ID.", Required = true };
        private readonly Option<string> _month = new("--month") { Description = "Target month (yyyy-MM or yyyy-MM-dd).", Required = true };
        private readonly Option<string> _content = new("--content") { Description = "Payroll title/content description.", Required = true };
        private readonly Option<decimal> _baseSalary = new("--base-salary") { Description = "Base salary." };
        private readonly Option<decimal> _jobSalary = new("--job-salary") { Description = "Job salary." };
        private readonly Option<decimal> _performanceBonus = new("--performance-bonus") { Description = "Performance bonus." };
        private readonly Option<decimal> _overtime = new("--overtime") { Description = "Overtime pay." };
        private readonly Option<decimal> _fullAttendance = new("--full-attendance") { Description = "Full attendance bonus." };
        private readonly Option<decimal> _otherAllowances = new("--other-allowances") { Description = "Other allowances." };
        private readonly Option<decimal> _lateEarly = new("--late-early") { Description = "Late/early deduction (negative)." };
        private readonly Option<decimal> _sickLeave = new("--sick-leave") { Description = "Sick leave deduction (negative)." };
        private readonly Option<decimal> _adminFines = new("--admin-fines") { Description = "Administrative fines (negative)." };
        private readonly Option<decimal> _pensionPersonal = new("--pension-personal") { Description = "Personal pension contribution." };
        private readonly Option<decimal> _medicalPersonal = new("--medical-personal") { Description = "Personal medical contribution." };
        private readonly Option<decimal> _unemploymentPersonal = new("--unemployment-personal") { Description = "Personal unemployment contribution." };
        private readonly Option<decimal> _housingFundPersonal = new("--housing-fund-personal") { Description = "Personal housing fund contribution." };
        private readonly Option<decimal> _specialDeduction = new("--special-deduction") { Description = "Special additional tax deduction." };
        private readonly Option<decimal> _incomeTax = new("--income-tax") { Description = "Personal income tax." };
        private readonly Option<string?> _currency = new("--currency") { Description = "Currency (defaults to server setting)." };
        private readonly Option<decimal?> _totalAmount = new("--total-amount") { Description = "Net paid amount (auto-calculated if omitted)." };
        private readonly Option<string?> _bankName = new("--bank-name") { Description = "Bank name (defaults to employee profile)." };
        private readonly Option<string?> _bankAccount = new("--bank-account") { Description = "Bank account (defaults to employee profile)." };
        private readonly Option<decimal> _pensionCompany = new("--pension-company") { Description = "Company pension contribution." };
        private readonly Option<decimal> _medicalCompany = new("--medical-company") { Description = "Company medical contribution." };
        private readonly Option<decimal> _unemploymentCompany = new("--unemployment-company") { Description = "Company unemployment contribution." };
        private readonly Option<decimal> _workInjuryCompany = new("--work-injury-company") { Description = "Company work injury contribution." };
        private readonly Option<decimal> _maternityCompany = new("--maternity-company") { Description = "Company maternity contribution." };
        private readonly Option<decimal> _housingFundCompany = new("--housing-fund-company") { Description = "Company housing fund contribution." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _user, _month, _content,
            _baseSalary, _jobSalary, _performanceBonus, _overtime, _fullAttendance, _otherAllowances,
            _lateEarly, _sickLeave, _adminFines,
            _pensionPersonal, _medicalPersonal, _unemploymentPersonal, _housingFundPersonal,
            _specialDeduction, _incomeTax,
            _currency, _totalAmount, _bankName, _bankAccount,
            _pensionCompany, _medicalCompany, _unemploymentCompany, _workInjuryCompany, _maternityCompany, _housingFundCompany
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var request = new SavePayrollRequest
            {
                OwnerId = context.GetValue(_user)!,
                TargetMonth = CliParsingHelper.ParseTargetMonth(context.GetValue(_month)!, "--month"),
                Content = context.GetValue(_content)!,
                BaseSalary = context.GetValue(_baseSalary),
                JobSalary = context.GetValue(_jobSalary),
                PerformanceBonus = context.GetValue(_performanceBonus),
                Overtime = context.GetValue(_overtime),
                FullAttendance = context.GetValue(_fullAttendance),
                OtherAllowances = context.GetValue(_otherAllowances),
                LateEarly = context.GetValue(_lateEarly),
                SickLeave = context.GetValue(_sickLeave),
                AdministrativeFines = context.GetValue(_adminFines),
                PensionPersonal = context.GetValue(_pensionPersonal),
                MedicalPersonal = context.GetValue(_medicalPersonal),
                UnemploymentPersonal = context.GetValue(_unemploymentPersonal),
                HousingFundPersonal = context.GetValue(_housingFundPersonal),
                SpecialAdditionalDeduction = context.GetValue(_specialDeduction),
                PersonalIncomeTax = context.GetValue(_incomeTax),
                Currency = context.GetValue(_currency),
                TotalAmount = context.GetValue(_totalAmount),
                BankName = context.GetValue(_bankName),
                BankAccount = context.GetValue(_bankAccount),
                PensionCompany = context.GetValue(_pensionCompany),
                MedicalCompany = context.GetValue(_medicalCompany),
                UnemploymentCompany = context.GetValue(_unemploymentCompany),
                WorkInjuryCompany = context.GetValue(_workInjuryCompany),
                MaternityCompany = context.GetValue(_maternityCompany),
                HousingFundCompany = context.GetValue(_housingFundCompany)
            };

            return await client.CreatePayrollAsync(request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            output.WriteLine("Payroll created.");
            WritePayrollDetail(output, ((PayrollResponse)result).Payroll);
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update an existing payroll record (unspecified fields are preserved).";

        private readonly Option<int> _id = new("--id") { Description = "Payroll ID.", Required = true };
        private readonly Option<string?> _month = new("--month") { Description = "Target month (yyyy-MM or yyyy-MM-dd)." };
        private readonly Option<string?> _content = new("--content") { Description = "Payroll title/content description." };
        private readonly Option<decimal?> _baseSalary = new("--base-salary") { Description = "Base salary." };
        private readonly Option<decimal?> _jobSalary = new("--job-salary") { Description = "Job salary." };
        private readonly Option<decimal?> _performanceBonus = new("--performance-bonus") { Description = "Performance bonus." };
        private readonly Option<decimal?> _overtime = new("--overtime") { Description = "Overtime pay." };
        private readonly Option<decimal?> _fullAttendance = new("--full-attendance") { Description = "Full attendance bonus." };
        private readonly Option<decimal?> _otherAllowances = new("--other-allowances") { Description = "Other allowances." };
        private readonly Option<decimal?> _lateEarly = new("--late-early") { Description = "Late/early deduction (negative)." };
        private readonly Option<decimal?> _sickLeave = new("--sick-leave") { Description = "Sick leave deduction (negative)." };
        private readonly Option<decimal?> _adminFines = new("--admin-fines") { Description = "Administrative fines (negative)." };
        private readonly Option<decimal?> _pensionPersonal = new("--pension-personal") { Description = "Personal pension contribution." };
        private readonly Option<decimal?> _medicalPersonal = new("--medical-personal") { Description = "Personal medical contribution." };
        private readonly Option<decimal?> _unemploymentPersonal = new("--unemployment-personal") { Description = "Personal unemployment contribution." };
        private readonly Option<decimal?> _housingFundPersonal = new("--housing-fund-personal") { Description = "Personal housing fund contribution." };
        private readonly Option<decimal?> _specialDeduction = new("--special-deduction") { Description = "Special additional tax deduction." };
        private readonly Option<decimal?> _incomeTax = new("--income-tax") { Description = "Personal income tax." };
        private readonly Option<string?> _currency = new("--currency") { Description = "Currency." };
        private readonly Option<decimal?> _totalAmount = new("--total-amount") { Description = "Explicit net paid amount." };
        private readonly Option<bool> _recalculateTotal = new("--recalculate-total") { Description = "Recalculate TotalAmount from updated components." };
        private readonly Option<string?> _bankName = new("--bank-name") { Description = "Bank name." };
        private readonly Option<string?> _bankAccount = new("--bank-account") { Description = "Bank account." };
        private readonly Option<decimal?> _pensionCompany = new("--pension-company") { Description = "Company pension contribution." };
        private readonly Option<decimal?> _medicalCompany = new("--medical-company") { Description = "Company medical contribution." };
        private readonly Option<decimal?> _unemploymentCompany = new("--unemployment-company") { Description = "Company unemployment contribution." };
        private readonly Option<decimal?> _workInjuryCompany = new("--work-injury-company") { Description = "Company work injury contribution." };
        private readonly Option<decimal?> _maternityCompany = new("--maternity-company") { Description = "Company maternity contribution." };
        private readonly Option<decimal?> _housingFundCompany = new("--housing-fund-company") { Description = "Company housing fund contribution." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _month, _content,
            _baseSalary, _jobSalary, _performanceBonus, _overtime, _fullAttendance, _otherAllowances,
            _lateEarly, _sickLeave, _adminFines,
            _pensionPersonal, _medicalPersonal, _unemploymentPersonal, _housingFundPersonal,
            _specialDeduction, _incomeTax,
            _currency, _totalAmount, _recalculateTotal, _bankName, _bankAccount,
            _pensionCompany, _medicalCompany, _unemploymentCompany, _workInjuryCompany, _maternityCompany, _housingFundCompany
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetPayrollAsync(id)).Payroll;

            var explicitTotal = context.GetValue(_totalAmount);
            var recalc = context.GetValue(_recalculateTotal);
            if (explicitTotal.HasValue && recalc)
            {
                throw new ArgumentException("Specify either --total-amount or --recalculate-total, not both.");
            }

            var monthStr = context.GetValue(_month);
            var request = new SavePayrollRequest
            {
                OwnerId = existing.OwnerId,
                TargetMonth = string.IsNullOrWhiteSpace(monthStr)
                    ? existing.TargetMonth
                    : CliParsingHelper.ParseTargetMonth(monthStr, "--month"),
                Content = context.GetValue(_content) ?? existing.Content,
                BaseSalary = context.GetValue(_baseSalary) ?? existing.BaseSalary,
                JobSalary = context.GetValue(_jobSalary) ?? existing.JobSalary,
                PerformanceBonus = context.GetValue(_performanceBonus) ?? existing.PerformanceBonus,
                Overtime = context.GetValue(_overtime) ?? existing.Overtime,
                FullAttendance = context.GetValue(_fullAttendance) ?? existing.FullAttendance,
                OtherAllowances = context.GetValue(_otherAllowances) ?? existing.OtherAllowances,
                LateEarly = context.GetValue(_lateEarly) ?? existing.LateEarly,
                SickLeave = context.GetValue(_sickLeave) ?? existing.SickLeave,
                AdministrativeFines = context.GetValue(_adminFines) ?? existing.AdministrativeFines,
                PensionPersonal = context.GetValue(_pensionPersonal) ?? existing.PensionPersonal,
                MedicalPersonal = context.GetValue(_medicalPersonal) ?? existing.MedicalPersonal,
                UnemploymentPersonal = context.GetValue(_unemploymentPersonal) ?? existing.UnemploymentPersonal,
                HousingFundPersonal = context.GetValue(_housingFundPersonal) ?? existing.HousingFundPersonal,
                SpecialAdditionalDeduction = context.GetValue(_specialDeduction) ?? existing.SpecialAdditionalDeduction,
                PersonalIncomeTax = context.GetValue(_incomeTax) ?? existing.PersonalIncomeTax,
                Currency = context.GetValue(_currency) ?? existing.Currency,
                TotalAmount = recalc ? null : (explicitTotal ?? existing.TotalAmount),
                BankName = context.GetValue(_bankName) ?? existing.BankName,
                BankAccount = context.GetValue(_bankAccount) ?? existing.BankAccount,
                PensionCompany = context.GetValue(_pensionCompany) ?? existing.PensionCompany,
                MedicalCompany = context.GetValue(_medicalCompany) ?? existing.MedicalCompany,
                UnemploymentCompany = context.GetValue(_unemploymentCompany) ?? existing.UnemploymentCompany,
                WorkInjuryCompany = context.GetValue(_workInjuryCompany) ?? existing.WorkInjuryCompany,
                MaternityCompany = context.GetValue(_maternityCompany) ?? existing.MaternityCompany,
                HousingFundCompany = context.GetValue(_housingFundCompany) ?? existing.HousingFundCompany
            };

            return await client.UpdatePayrollAsync(id, request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            output.WriteLine("Payroll updated.");
            WritePayrollDetail(output, ((PayrollResponse)result).Payroll);
        }
    }

    private sealed class ExportHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "export";
        protected override string Description => "Export payroll records as CSV (requires CanManagePayroll).";

        private readonly Option<string?> _user = new("--user") { Description = "Filter by employee user ID." };
        private readonly Option<int?> _year = new("--year") { Description = "Filter by year (e.g. 2026)." };
        private readonly Option<string?> _output = new("--output") { Description = "Optional file path to save the CSV." };

        protected override IEnumerable<Option> CommandOptions() => [_user, _year, _output];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var csv = await client.ExportPayrollsCsvAsync(context.GetValue(_user), context.GetValue(_year));
            var outputPath = context.GetValue(_output);
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                var fullPath = Path.GetFullPath(outputPath);
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var tempPath = Path.Combine(directory ?? ".", $".empl-csv-{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllTextAsync(tempPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                    File.Move(tempPath, fullPath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }

                return new ExportedPayrollSummary(fullPath, csv.Length, null);
            }

            return new ExportedPayrollSummary(null, csv.Length, csv);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var summary = (ExportedPayrollSummary)result;
            if (!string.IsNullOrWhiteSpace(summary.OutputPath))
            {
                output.WriteLine($"Exported payroll CSV to {summary.OutputPath} ({CliParsingHelper.FmtInt(summary.Characters)} chars)");
                return;
            }

            output.Write(summary.Csv ?? string.Empty);
        }
    }

    private sealed record ExportedPayrollSummary(string? OutputPath, int Characters, string? Csv);

    private static void WritePayrollList(TextWriter output, ListPayrollsResponse response)
    {
        if (response.Payrolls.Count == 0)
        {
            output.WriteLine("No payroll records found.");
            return;
        }

        foreach (var p in response.Payrolls)
        {
            var owner = p.OwnerDisplayName ?? p.OwnerUserName ?? p.OwnerId;
            output.WriteLine(
                $"#{CliParsingHelper.FmtInt(p.Id)} [{CliParsingHelper.FmtYearMonth(p.TargetMonth)}] {owner} | Net: {CliParsingHelper.FmtDecimal(p.TotalAmount)} {p.Currency} | Cost: {CliParsingHelper.FmtDecimal(p.TotalCompanyCost)} {p.Currency} | {p.Content}");
        }
    }

    private static void WritePayrollDetail(TextWriter output, PayrollDto p)
    {
        output.WriteLine($"ID:                 #{CliParsingHelper.FmtInt(p.Id)}");
        output.WriteLine($"Employee:           {p.OwnerDisplayName ?? "-"} ({p.OwnerUserName ?? p.OwnerId})");
        output.WriteLine($"Target Month:       {CliParsingHelper.FmtYearMonth(p.TargetMonth)}");
        output.WriteLine($"Content:            {p.Content}");
        output.WriteLine($"Total Earnings:     {CliParsingHelper.FmtDecimal(p.TotalEarnings)} {p.Currency}");
        output.WriteLine($"Total Deductions:   {CliParsingHelper.FmtDecimal(p.TotalDeductions)} {p.Currency}");
        output.WriteLine($"Personal Insurance: {CliParsingHelper.FmtDecimal(p.TotalPersonalInsurance)} {p.Currency}");
        output.WriteLine($"Income Tax:         {CliParsingHelper.FmtDecimal(p.PersonalIncomeTax)} {p.Currency}");
        output.WriteLine($"Net Paid:           {CliParsingHelper.FmtDecimal(p.TotalAmount)} {p.Currency}");
        output.WriteLine($"Company Insurance:  {CliParsingHelper.FmtDecimal(p.TotalCompanyInsurance)} {p.Currency}");
        output.WriteLine($"Total Company Cost: {CliParsingHelper.FmtDecimal(p.TotalCompanyCost)} {p.Currency}");
        if (!string.IsNullOrWhiteSpace(p.BankName) || !string.IsNullOrWhiteSpace(p.BankAccount))
        {
            output.WriteLine($"Bank:               {p.BankName ?? "-"} / {p.BankAccount ?? "-"}");
        }
    }
}
