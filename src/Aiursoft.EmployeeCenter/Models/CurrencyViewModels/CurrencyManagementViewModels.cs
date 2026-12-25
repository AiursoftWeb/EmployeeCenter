using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.CurrencyViewModels;

public class CurrencyManagementViewModel : UiStackLayoutViewModel
{
    public CurrencyManagementViewModel() => PageTitle = "Currency & Exchange Rate Management";
    public IReadOnlyList<CurrencyDefinition> Currencies { get; init; } = [];
    public IReadOnlyList<ExchangeRateDefinition> ExchangeRates { get; init; } = [];
    public bool CanManage { get; init; }
}

public class CreateCurrencyViewModel
{
    [Required, RegularExpression("^[A-Za-z]{3}$")]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(10)]
    public string Symbol { get; set; } = string.Empty;

    [Range(0, 4)]
    public int DecimalPlaces { get; set; } = 2;

    public int DisplayOrder { get; set; }
}

public class EditCurrencyViewModel
{
    [Required, RegularExpression("^[A-Za-z0-9_-]{1,10}$")]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(10)]
    public string Symbol { get; set; } = string.Empty;

    [Range(0, 4)]
    public int DecimalPlaces { get; set; } = 2;

    public int DisplayOrder { get; set; }

    public long Version { get; set; }
}

public class CurrencyStateViewModel
{
    [Required, RegularExpression("^[A-Za-z0-9_-]{1,10}$")]
    public string Code { get; set; } = string.Empty;

    public long Version { get; set; }
}

public class CreateExchangeRateViewModel
{
    [Required, RegularExpression("^[A-Za-z0-9_-]{1,10}$")]
    public string FromCurrencyCode { get; set; } = string.Empty;

    [Required, RegularExpression("^[A-Za-z0-9_-]{1,10}$")]
    public string ToCurrencyCode { get; set; } = string.Empty;

    [Range(typeof(decimal), "0.00000001", "99999999999.99999999", ParseLimitsInInvariantCulture = true)]
    public decimal Rate { get; set; }

    [DataType(DataType.Date)]
    public DateTime EffectiveFrom { get; set; } = DateTime.UtcNow.Date;

    [MaxLength(100)]
    public string? Source { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }
}

public class ExchangeRateStateViewModel
{
    public Guid Id { get; set; }
    public long Version { get; set; }
}
