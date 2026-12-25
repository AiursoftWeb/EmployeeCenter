namespace Aiursoft.EmployeeCenter.Entities;

public static class ExpensePaymentSourceCodes
{
    public const string EmployeePersonalAdvance = nameof(EmployeePersonalAdvance);
    public const string CompanyBankTransfer = nameof(CompanyBankTransfer);

    public const string EmployeePersonalAdvanceLabel = "Employee Personal Advance";
    public const string CompanyBankTransferLabel = "Company Bank Transfer";

    public static bool IsValidNewSource(string? value) =>
        value is EmployeePersonalAdvance or CompanyBankTransfer;

    public static bool IsCompanyPaid(string? value) =>
        string.Equals(value, CompanyBankTransfer, StringComparison.Ordinal);

    public static bool IsEmployeeReimbursable(string? value) => !IsCompanyPaid(value);

    public static string GetDisplayLabel(string? value) => value switch
    {
        EmployeePersonalAdvance => EmployeePersonalAdvanceLabel,
        CompanyBankTransfer => CompanyBankTransferLabel,
        null or "" => "Legacy / Unspecified",
        _ => $"Legacy / {value}"
    };

    public static string GetProjectCostSourceLineId(int costObjectId, string? value) =>
        $"{costObjectId}:{(IsCompanyPaid(value) ? CompanyBankTransfer : EmployeePersonalAdvance)}";

    public static bool IsCompanyPaidProjectCostSourceLine(string sourceLineId) =>
        sourceLineId.EndsWith($":{CompanyBankTransfer}", StringComparison.Ordinal);
}
