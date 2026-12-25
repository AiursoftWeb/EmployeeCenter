using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.PayrollViewModels;

public class EditViewModel : UiStackLayoutViewModel
{
    public EditViewModel()
    {
        PageTitle = "Edit Payroll";
    }

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Id")]
    public int Id { get; set; }

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "User")]
    [MaxLength(255, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public required string UserId { get; set; }

    public List<User> AllUsers { get; set; } = [];

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Target Month")]
    [DataType(DataType.Date)]
    public DateTime TargetMonth { get; set; }

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Content (Markdown)")]
    [MaxLength(2000, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string Content { get; set; } = string.Empty;

    // Earnings
    [Display(Name = "Base Salary")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal BaseSalary { get; set; }
    [Display(Name = "Job Salary")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal JobSalary { get; set; }
    [Display(Name = "Performance Bonus")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal PerformanceBonus { get; set; }
    [Display(Name = "Overtime")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal Overtime { get; set; }
    [Display(Name = "Full Attendance")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal FullAttendance { get; set; }
    [Display(Name = "Other Allowances")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal OtherAllowances { get; set; }

    // Deductions
    [Display(Name = "Late/Early")]
    [Range(typeof(decimal), "-999999999999999.99", "0", ParseLimitsInInvariantCulture = true)]
    public decimal LateEarly { get; set; }
    [Display(Name = "Sick Leave")]
    [Range(typeof(decimal), "-999999999999999.99", "0", ParseLimitsInInvariantCulture = true)]
    public decimal SickLeave { get; set; }
    [Display(Name = "Administrative Fines")]
    [Range(typeof(decimal), "-999999999999999.99", "0", ParseLimitsInInvariantCulture = true)]
    public decimal AdministrativeFines { get; set; }

    // Insurances (Personal)
    [Display(Name = "Pension (Personal)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal PensionPersonal { get; set; }
    [Display(Name = "Medical (Personal)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal MedicalPersonal { get; set; }
    [Display(Name = "Unemployment (Personal)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal UnemploymentPersonal { get; set; }
    [Display(Name = "Housing Fund (Personal)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal HousingFundPersonal { get; set; }

    // Tax
    [Display(Name = "Special Additional Deduction")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal SpecialAdditionalDeduction { get; set; }
    [Display(Name = "Personal Income Tax")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal PersonalIncomeTax { get; set; }

    // Actual
    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Currency")]
    [MaxLength(10, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string Currency { get; set; } = "CNY";

    public IReadOnlyList<Models.CurrencyViewModels.CurrencyOption> CurrencyOptions { get; set; } = [];

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Total Amount")]
    [DataType(DataType.Currency)]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal TotalAmount { get; set; }

    [Display(Name = "Bank Name")]
    [MaxLength(100, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string? BankName { get; set; }
    [Display(Name = "Bank Account")]
    [MaxLength(100, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string? BankAccount { get; set; }

    // Company Costs
    [Display(Name = "Pension (Company)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal PensionCompany { get; set; }
    [Display(Name = "Medical (Company)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal MedicalCompany { get; set; }
    [Display(Name = "Unemployment (Company)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal UnemploymentCompany { get; set; }
    [Display(Name = "Work Injury (Company)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal WorkInjuryCompany { get; set; }
    [Display(Name = "Maternity (Company)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal MaternityCompany { get; set; }
    [Display(Name = "Housing Fund (Company)")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal HousingFundCompany { get; set; }
}
