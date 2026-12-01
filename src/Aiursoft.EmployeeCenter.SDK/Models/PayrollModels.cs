using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class PayrollDto
{
    public int Id { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public string? OwnerUserName { get; set; }
    public string? OwnerDisplayName { get; set; }
    public DateTime TargetMonth { get; set; }
    public string Content { get; set; } = string.Empty;

    // Earnings
    public decimal BaseSalary { get; set; }
    public decimal JobSalary { get; set; }
    public decimal PerformanceBonus { get; set; }
    public decimal Overtime { get; set; }
    public decimal FullAttendance { get; set; }
    public decimal OtherAllowances { get; set; }

    // Deductions (conventionally negative)
    public decimal LateEarly { get; set; }
    public decimal SickLeave { get; set; }
    public decimal AdministrativeFines { get; set; }

    // Personal Insurances
    public decimal PensionPersonal { get; set; }
    public decimal MedicalPersonal { get; set; }
    public decimal UnemploymentPersonal { get; set; }
    public decimal HousingFundPersonal { get; set; }

    // Tax
    public decimal SpecialAdditionalDeduction { get; set; }
    public decimal PersonalIncomeTax { get; set; }

    // Actual Paid
    public string Currency { get; set; } = "CNY";
    public decimal TotalAmount { get; set; }
    public string? BankName { get; set; }
    public string? BankAccount { get; set; }

    // Company Costs
    public decimal PensionCompany { get; set; }
    public decimal MedicalCompany { get; set; }
    public decimal UnemploymentCompany { get; set; }
    public decimal WorkInjuryCompany { get; set; }
    public decimal MaternityCompany { get; set; }
    public decimal HousingFundCompany { get; set; }

    // Computed summaries
    public decimal TotalEarnings { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal TotalPersonalInsurance { get; set; }
    public decimal TotalCompanyInsurance { get; set; }
    public decimal TotalCompanyCost { get; set; }

    public DateTime CreationTime { get; set; }
}

public sealed class ListPayrollsResponse : AiurResponse
{
    public List<PayrollDto> Payrolls { get; set; } = [];
}

public sealed class PayrollResponse : AiurResponse
{
    public PayrollDto Payroll { get; set; } = new();
}

public sealed class SavePayrollRequest
{
    [MaxLength(255)]
    public string? OwnerId { get; set; }

    [Required]
    public DateTime TargetMonth { get; set; }

    [Required]
    [MaxLength(2000)]
    public string Content { get; set; } = string.Empty;

    // Earnings
    public decimal BaseSalary { get; set; }
    public decimal JobSalary { get; set; }
    public decimal PerformanceBonus { get; set; }
    public decimal Overtime { get; set; }
    public decimal FullAttendance { get; set; }
    public decimal OtherAllowances { get; set; }

    // Deductions (conventionally negative)
    public decimal LateEarly { get; set; }
    public decimal SickLeave { get; set; }
    public decimal AdministrativeFines { get; set; }

    // Personal Insurances
    public decimal PensionPersonal { get; set; }
    public decimal MedicalPersonal { get; set; }
    public decimal UnemploymentPersonal { get; set; }
    public decimal HousingFundPersonal { get; set; }

    // Tax
    public decimal SpecialAdditionalDeduction { get; set; }
    public decimal PersonalIncomeTax { get; set; }

    // Actual Paid
    [MaxLength(10)]
    public string? Currency { get; set; }

    /// <summary>
    /// Net paid amount. When null, calculated as
    /// TotalEarnings + TotalDeductions - TotalPersonalInsurance - PersonalIncomeTax.
    /// </summary>
    public decimal? TotalAmount { get; set; }

    [MaxLength(100)]
    public string? BankName { get; set; }

    [MaxLength(100)]
    public string? BankAccount { get; set; }

    // Company Costs
    public decimal PensionCompany { get; set; }
    public decimal MedicalCompany { get; set; }
    public decimal UnemploymentCompany { get; set; }
    public decimal WorkInjuryCompany { get; set; }
    public decimal MaternityCompany { get; set; }
    public decimal HousingFundCompany { get; set; }
}
