using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum ExpenseLimitBasis
{
    PerItem,
    PerNight,
    PerAttendee,
    PerKilometre
}

public enum ExpenseStandardSeverity
{
    Warning,
    Block
}

public class ExpenseStandard : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public int CompanyEntityId { get; set; }
    [ForeignKey(nameof(CompanyEntityId))] public CompanyEntity? CompanyEntity { get; set; }
    [Required, MaxLength(50)] public required string CategoryCode { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public ExpenseLimitBasis LimitBasis { get; set; }
    public decimal LimitAmount { get; set; }
    public ExpenseStandardSeverity Severity { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public bool IsActive { get; set; } = true;
    public long RuleVersion { get; set; } = 1;
    [Required, MaxLength(255)] public required string CreatedById { get; set; }
    [MaxLength(100)] public required string CreatedByDisplayName { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
}

public class ExpenseStandardEvaluation
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid EvaluationBatchId { get; init; }
    public Guid ExpenseClaimId { get; init; }
    [ForeignKey(nameof(ExpenseClaimId))] public ExpenseClaim? ExpenseClaim { get; init; }
    public long ExpenseItemId { get; init; }
    [ForeignKey(nameof(ExpenseItemId))] public ExpenseItem? ExpenseItem { get; init; }
    public long ExpenseStandardId { get; init; }
    [ForeignKey(nameof(ExpenseStandardId))] public ExpenseStandard? ExpenseStandard { get; init; }
    public long RuleVersion { get; init; }
    [Required, MaxLength(50)] public required string CategoryCode { get; init; }
    [Required, MaxLength(10)] public required string Currency { get; init; }
    public ExpenseLimitBasis LimitBasis { get; init; }
    public decimal UnitCount { get; init; }
    public decimal LimitAmount { get; init; }
    public decimal AllowedAmount { get; init; }
    public decimal ActualAmount { get; init; }
    public ExpenseStandardSeverity Severity { get; init; }
    public bool IsBreach { get; init; }
    [Required, MaxLength(500)] public required string ResultMessage { get; init; }
    public DateTime EvaluatedAt { get; init; } = DateTime.UtcNow;
}
