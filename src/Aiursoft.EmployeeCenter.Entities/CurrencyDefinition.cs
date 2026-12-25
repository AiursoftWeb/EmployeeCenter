using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class CurrencyDefinition : IConcurrencyVersioned
{
    [Key]
    [StringLength(10, MinimumLength = 1)]
    [RegularExpression("^[A-Z0-9_-]{1,10}$")]
    public required string Code { get; set; }

    [Required, MaxLength(100)]
    public required string Name { get; set; }

    [Required, MaxLength(10)]
    public required string Symbol { get; set; }

    [Range(0, 4)]
    public int DecimalPlaces { get; set; } = 2;

    public int DisplayOrder { get; set; }

    public bool IsActive { get; set; } = true;

    public long Version { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;

    [MaxLength(255)]
    public string? CreatedById { get; init; }

    [MaxLength(100)]
    public string? CreatedByDisplayName { get; init; }

    [MaxLength(255)]
    public string? UpdatedById { get; set; }

    [MaxLength(100)]
    public string? UpdatedByDisplayName { get; set; }

    public ICollection<ExchangeRateDefinition> RatesFrom { get; init; } = new List<ExchangeRateDefinition>();

    public ICollection<ExchangeRateDefinition> RatesTo { get; init; } = new List<ExchangeRateDefinition>();
}
