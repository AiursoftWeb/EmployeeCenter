using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ExpenseClaimViewModels;

public class ExpenseRuleManagementViewModel : UiStackLayoutViewModel
{
    public ExpenseRuleManagementViewModel() => PageTitle = "Expense Rule Management";
    public IReadOnlyList<CompanyEntity> Companies { get; init; } = [];
    public IReadOnlyList<ExpenseStandard> Standards { get; init; } = [];
    public IReadOnlyList<ExpenseDetailDefinition> Definitions { get; init; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; init; } = [];
    public IReadOnlyList<string> SupportedCategories { get; init; } = [];
}

public class CreateExpenseStandardViewModel
{
    public int CompanyEntityId { get; set; }
    [Required, MaxLength(50)] public string CategoryCode { get; set; } = string.Empty;
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
    public ExpenseLimitBasis LimitBasis { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal LimitAmount { get; set; }
    public ExpenseStandardSeverity Severity { get; set; }
    [DataType(DataType.Date)] public DateTime EffectiveFrom { get; set; } = DateTime.UtcNow.Date;
    [DataType(DataType.Date)] public DateTime? EffectiveTo { get; set; }
}

public class CreateExpenseDefinitionViewModel
{
    public int CompanyEntityId { get; set; }
    [Required, RegularExpression("^[A-Z][A-Z0-9_]{0,49}$")] public string Key { get; set; } = string.Empty;
    [Required, MaxLength(100)] public string DisplayName { get; set; } = string.Empty;
    public ExpenseFieldDataType DataType { get; set; }
    public bool IsRequired { get; set; }
    [Range(1, 1000)] public int? MaxLength { get; set; }
    [DataType(System.ComponentModel.DataAnnotations.DataType.Date)] public DateTime EffectiveFrom { get; set; } = DateTime.UtcNow.Date;
}
