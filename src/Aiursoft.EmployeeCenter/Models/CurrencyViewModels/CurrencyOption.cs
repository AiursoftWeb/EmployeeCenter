namespace Aiursoft.EmployeeCenter.Models.CurrencyViewModels;

public sealed record CurrencyOption(
    string Code,
    string Label,
    bool IsActive,
    int DecimalPlaces = 2,
    string Symbol = "");
