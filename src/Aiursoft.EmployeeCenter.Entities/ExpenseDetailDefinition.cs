using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum ExpenseFieldDataType
{
    Text,
    Integer,
    Decimal,
    Date,
    Boolean
}

public class ExpenseDetailDefinition : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public int CompanyEntityId { get; set; }
    [ForeignKey(nameof(CompanyEntityId))] public CompanyEntity? CompanyEntity { get; set; }
    [Required, MaxLength(50)] public required string CategoryCode { get; set; }
    [Required, MaxLength(50)] public required string Key { get; set; }
    [Required, MaxLength(100)] public required string DisplayName { get; set; }
    public ExpenseFieldDataType DataType { get; set; }
    public bool IsRequired { get; set; }
    public int? MaxLength { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
    public ICollection<ExpenseDetailValue> Values { get; init; } = new List<ExpenseDetailValue>();
}

public class ExpenseDetailValue : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public long ExpenseItemId { get; set; }
    [ForeignKey(nameof(ExpenseItemId))] public ExpenseItem? ExpenseItem { get; set; }
    public long DefinitionId { get; set; }
    [ForeignKey(nameof(DefinitionId))] public ExpenseDetailDefinition? Definition { get; set; }
    [MaxLength(1000)] public string? TextValue { get; set; }
    public long? IntegerValue { get; set; }
    public decimal? DecimalValue { get; set; }
    public DateTime? DateValue { get; set; }
    public bool? BooleanValue { get; set; }
    public long Version { get; set; }
}
