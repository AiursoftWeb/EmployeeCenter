namespace Aiursoft.EmployeeCenter.Services.ProjectFinance;

public sealed class PrepaymentDraftBudgetException(decimal available, decimal entered, string currency)
    : InvalidOperationException("The procurement prepayment draft exceeds the available project budget.")
{
    public decimal Available { get; } = available;
    public decimal Entered { get; } = entered;
    public decimal Shortfall => Entered - Available;
    public string Currency { get; } = currency;
}
