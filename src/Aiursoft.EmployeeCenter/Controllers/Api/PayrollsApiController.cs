using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.CSTools.Tools;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.PayrollViewModels;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/payrolls")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class PayrollsApiController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    GlobalSettingsService globalSettingsService) : ControllerBase
{
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] int? year, [FromQuery] int? month)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return this.InvalidInput("Month must be between 1 and 12.");
        }

        var query = dbContext.Payrolls
            .AsNoTracking()
            .Include(p => p.Owner)
            .Where(p => p.OwnerId == user.Id);

        if (year.HasValue)
        {
            query = query.Where(p => p.TargetMonth.Year == year.Value);
        }

        if (month.HasValue)
        {
            query = query.Where(p => p.TargetMonth.Month == month.Value);
        }

        var payrolls = await query
            .OrderByDescending(p => p.TargetMonth)
            .ThenByDescending(p => p.CreationTime)
            .ToListAsync();

        return this.Protocol(new ListPayrollsResponse
        {
            Code = Code.ResultShown,
            Message = "Your payroll records retrieved.",
            Payrolls = payrolls.Select(ToDto).ToList()
        });
    }

    [HttpGet]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManagePayroll)]
    public async Task<IActionResult> List([FromQuery] string? userId, [FromQuery] int? year, [FromQuery] int? month)
    {
        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return this.InvalidInput("Month must be between 1 and 12.");
        }

        var query = dbContext.Payrolls
            .AsNoTracking()
            .Include(p => p.Owner)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(userId))
        {
            var trimmedUserId = userId.Trim();
            query = query.Where(p => p.OwnerId == trimmedUserId);
        }

        if (year.HasValue)
        {
            query = query.Where(p => p.TargetMonth.Year == year.Value);
        }

        if (month.HasValue)
        {
            query = query.Where(p => p.TargetMonth.Month == month.Value);
        }

        var payrolls = await query
            .OrderByDescending(p => p.TargetMonth)
            .ThenByDescending(p => p.CreationTime)
            .ToListAsync();

        return this.Protocol(new ListPayrollsResponse
        {
            Code = Code.ResultShown,
            Message = "Payroll records retrieved.",
            Payrolls = payrolls.Select(ToDto).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var payroll = await dbContext.Payrolls
            .AsNoTracking()
            .Include(p => p.Owner)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (payroll == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Payroll #{id} was not found."
            });
        }

        var canManage = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManagePayroll)).Succeeded;
        if (payroll.OwnerId != user.Id && !canManage)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to view this payroll record."
            });
        }

        return this.Protocol(new PayrollResponse
        {
            Code = Code.ResultShown,
            Message = "Payroll record retrieved.",
            Payroll = ToDto(payroll)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManagePayroll)]
    public async Task<IActionResult> Create([FromBody] SavePayrollRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.OwnerId))
        {
            return this.InvalidInput("OwnerId is required when creating a payroll record.");
        }

        var owner = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == request.OwnerId.Trim());
        if (owner == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"User '{request.OwnerId}' was not found."
            });
        }

        var currency = string.IsNullOrWhiteSpace(request.Currency)
            ? await globalSettingsService.GetSettingValueAsync(SettingsMap.DefaultPayrollCurrency)
            : request.Currency.Trim();

        var totalAmount = request.TotalAmount ?? ComputeNetAmount(request);
        var payroll = new Payroll
        {
            OwnerId = owner.Id,
            Owner = owner,
            TargetMonth = request.TargetMonth,
            Content = request.Content.Trim(),
            BaseSalary = request.BaseSalary,
            JobSalary = request.JobSalary,
            PerformanceBonus = request.PerformanceBonus,
            Overtime = request.Overtime,
            FullAttendance = request.FullAttendance,
            OtherAllowances = request.OtherAllowances,
            LateEarly = request.LateEarly,
            SickLeave = request.SickLeave,
            AdministrativeFines = request.AdministrativeFines,
            PensionPersonal = request.PensionPersonal,
            MedicalPersonal = request.MedicalPersonal,
            UnemploymentPersonal = request.UnemploymentPersonal,
            HousingFundPersonal = request.HousingFundPersonal,
            SpecialAdditionalDeduction = request.SpecialAdditionalDeduction,
            PersonalIncomeTax = request.PersonalIncomeTax,
            Currency = currency,
            TotalAmount = totalAmount,
            BankName = string.IsNullOrWhiteSpace(request.BankName) ? owner.BankName : request.BankName.Trim(),
            BankAccount = string.IsNullOrWhiteSpace(request.BankAccount) ? owner.BankAccount : request.BankAccount.Trim(),
            PensionCompany = request.PensionCompany,
            MedicalCompany = request.MedicalCompany,
            UnemploymentCompany = request.UnemploymentCompany,
            WorkInjuryCompany = request.WorkInjuryCompany,
            MaternityCompany = request.MaternityCompany,
            HousingFundCompany = request.HousingFundCompany
        };

        dbContext.Payrolls.Add(payroll);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new PayrollResponse
        {
            Code = Code.JobDone,
            Message = $"Payroll #{payroll.Id} created.",
            Payroll = ToDto(payroll)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManagePayroll)]
    public async Task<IActionResult> Update(int id, [FromBody] SavePayrollRequest request)
    {
        var payroll = await dbContext.Payrolls
            .Include(p => p.Owner)
            .FirstOrDefaultAsync(p => p.Id == id);
        if (payroll == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Payroll #{id} was not found."
            });
        }

        payroll.TargetMonth = request.TargetMonth;
        payroll.Content = request.Content.Trim();
        payroll.BaseSalary = request.BaseSalary;
        payroll.JobSalary = request.JobSalary;
        payroll.PerformanceBonus = request.PerformanceBonus;
        payroll.Overtime = request.Overtime;
        payroll.FullAttendance = request.FullAttendance;
        payroll.OtherAllowances = request.OtherAllowances;
        payroll.LateEarly = request.LateEarly;
        payroll.SickLeave = request.SickLeave;
        payroll.AdministrativeFines = request.AdministrativeFines;
        payroll.PensionPersonal = request.PensionPersonal;
        payroll.MedicalPersonal = request.MedicalPersonal;
        payroll.UnemploymentPersonal = request.UnemploymentPersonal;
        payroll.HousingFundPersonal = request.HousingFundPersonal;
        payroll.SpecialAdditionalDeduction = request.SpecialAdditionalDeduction;
        payroll.PersonalIncomeTax = request.PersonalIncomeTax;
        if (!string.IsNullOrWhiteSpace(request.Currency))
        {
            payroll.Currency = request.Currency.Trim();
        }

        payroll.TotalAmount = request.TotalAmount ?? ComputeNetAmount(request);
        payroll.BankName = string.IsNullOrWhiteSpace(request.BankName) ? null : request.BankName.Trim();
        payroll.BankAccount = string.IsNullOrWhiteSpace(request.BankAccount) ? null : request.BankAccount.Trim();
        payroll.PensionCompany = request.PensionCompany;
        payroll.MedicalCompany = request.MedicalCompany;
        payroll.UnemploymentCompany = request.UnemploymentCompany;
        payroll.WorkInjuryCompany = request.WorkInjuryCompany;
        payroll.MaternityCompany = request.MaternityCompany;
        payroll.HousingFundCompany = request.HousingFundCompany;

        await dbContext.SaveChangesAsync();

        return this.Protocol(new PayrollResponse
        {
            Code = Code.JobDone,
            Message = $"Payroll #{payroll.Id} updated.",
            Payroll = ToDto(payroll)
        });
    }

    [HttpGet("export")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManagePayroll)]
    public async Task<IActionResult> Export([FromQuery] string? userId, [FromQuery] int? year)
    {
        var query = dbContext.Payrolls
            .AsNoTracking()
            .Include(p => p.Owner)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(userId))
        {
            var trimmedUserId = userId.Trim();
            query = query.Where(p => p.OwnerId == trimmedUserId);
        }

        if (year.HasValue)
        {
            query = query.Where(p => p.TargetMonth.Year == year.Value);
        }

        var list = await query
            .OrderByDescending(p => p.TargetMonth)
            .ThenByDescending(p => p.CreationTime)
            .ToListAsync();

        var exportList = list.Select(p => new PayrollExportViewModel
        {
            Id = p.Id,
            OwnerId = p.OwnerId,
            OwnerName = p.Owner.UserName ?? string.Empty,
            TargetMonth = p.TargetMonth,
            Content = p.Content,
            BaseSalary = p.BaseSalary,
            JobSalary = p.JobSalary,
            PerformanceBonus = p.PerformanceBonus,
            Overtime = p.Overtime,
            FullAttendance = p.FullAttendance,
            OtherAllowances = p.OtherAllowances,
            LateEarly = p.LateEarly,
            SickLeave = p.SickLeave,
            AdministrativeFines = p.AdministrativeFines,
            PensionPersonal = p.PensionPersonal,
            MedicalPersonal = p.MedicalPersonal,
            UnemploymentPersonal = p.UnemploymentPersonal,
            HousingFundPersonal = p.HousingFundPersonal,
            SpecialAdditionalDeduction = p.SpecialAdditionalDeduction,
            PersonalIncomeTax = p.PersonalIncomeTax,
            Currency = p.Currency,
            TotalAmount = p.TotalAmount,
            BankName = p.BankName ?? string.Empty,
            BankAccount = p.BankAccount ?? string.Empty,
            PensionCompany = p.PensionCompany,
            MedicalCompany = p.MedicalCompany,
            UnemploymentCompany = p.UnemploymentCompany,
            WorkInjuryCompany = p.WorkInjuryCompany,
            MaternityCompany = p.MaternityCompany,
            HousingFundCompany = p.HousingFundCompany,
            CreationTime = p.CreationTime
        }).ToList();

        var csv = exportList.ToCsv();
        var fileName = $"payrolls-{DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.csv";
        return File(csv, "text/csv; charset=utf-8", fileName);
    }

    private static decimal ComputeNetAmount(SavePayrollRequest request)
    {
        var totalEarnings = request.BaseSalary + request.JobSalary + request.PerformanceBonus +
                            request.Overtime + request.FullAttendance + request.OtherAllowances;
        var totalDeductions = request.LateEarly + request.SickLeave + request.AdministrativeFines;
        var totalPersonalInsurance = request.PensionPersonal + request.MedicalPersonal +
                                     request.UnemploymentPersonal + request.HousingFundPersonal;
        return totalEarnings + totalDeductions - totalPersonalInsurance - request.PersonalIncomeTax;
    }

    private static PayrollDto ToDto(Payroll p)
    {
        var totalEarnings = p.BaseSalary + p.JobSalary + p.PerformanceBonus + p.Overtime + p.FullAttendance + p.OtherAllowances;
        var totalDeductions = p.LateEarly + p.SickLeave + p.AdministrativeFines;
        var totalPersonalInsurance = p.PensionPersonal + p.MedicalPersonal + p.UnemploymentPersonal + p.HousingFundPersonal;
        var totalCompanyInsurance = p.PensionCompany + p.MedicalCompany + p.UnemploymentCompany +
                                    p.WorkInjuryCompany + p.MaternityCompany + p.HousingFundCompany;

        return new PayrollDto
        {
            Id = p.Id,
            OwnerId = p.OwnerId,
            OwnerUserName = p.Owner.UserName,
            OwnerDisplayName = p.Owner.DisplayName,
            TargetMonth = p.TargetMonth,
            Content = p.Content,
            BaseSalary = p.BaseSalary,
            JobSalary = p.JobSalary,
            PerformanceBonus = p.PerformanceBonus,
            Overtime = p.Overtime,
            FullAttendance = p.FullAttendance,
            OtherAllowances = p.OtherAllowances,
            LateEarly = p.LateEarly,
            SickLeave = p.SickLeave,
            AdministrativeFines = p.AdministrativeFines,
            PensionPersonal = p.PensionPersonal,
            MedicalPersonal = p.MedicalPersonal,
            UnemploymentPersonal = p.UnemploymentPersonal,
            HousingFundPersonal = p.HousingFundPersonal,
            SpecialAdditionalDeduction = p.SpecialAdditionalDeduction,
            PersonalIncomeTax = p.PersonalIncomeTax,
            Currency = p.Currency,
            TotalAmount = p.TotalAmount,
            BankName = p.BankName,
            BankAccount = p.BankAccount,
            PensionCompany = p.PensionCompany,
            MedicalCompany = p.MedicalCompany,
            UnemploymentCompany = p.UnemploymentCompany,
            WorkInjuryCompany = p.WorkInjuryCompany,
            MaternityCompany = p.MaternityCompany,
            HousingFundCompany = p.HousingFundCompany,
            TotalEarnings = totalEarnings,
            TotalDeductions = totalDeductions,
            TotalPersonalInsurance = totalPersonalInsurance,
            TotalCompanyInsurance = totalCompanyInsurance,
            TotalCompanyCost = totalEarnings + totalCompanyInsurance,
            CreationTime = p.CreationTime
        };
    }
}
