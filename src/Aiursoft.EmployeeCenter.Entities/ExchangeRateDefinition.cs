using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ExchangeRateDefinition : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required, StringLength(10, MinimumLength = 1)]
    public required string FromCurrencyCode { get; init; }

    [ForeignKey(nameof(FromCurrencyCode))]
    public CurrencyDefinition? FromCurrency { get; init; }

    [Required, StringLength(10, MinimumLength = 1)]
    public required string ToCurrencyCode { get; init; }

    [ForeignKey(nameof(ToCurrencyCode))]
    public CurrencyDefinition? ToCurrency { get; init; }

    [Range(typeof(decimal), "0.00000001", "99999999999.99999999")]
    public decimal Rate { get; init; }

    public DateTime EffectiveFrom { get; init; }

    [MaxLength(100)]
    public string? Source { get; init; }

    [MaxLength(500)]
    public string? Note { get; init; }

    public bool IsActive { get; set; } = true;

    public long Version { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    [MaxLength(255)]
    public string? CreatedById { get; init; }

    [MaxLength(100)]
    public string? CreatedByDisplayName { get; init; }

    public DateTime? DeactivatedAt { get; set; }

    [MaxLength(255)]
    public string? DeactivatedById { get; set; }

    [MaxLength(100)]
    public string? DeactivatedByDisplayName { get; set; }
}
