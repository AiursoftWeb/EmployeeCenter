namespace Aiursoft.EmployeeCenter.Entities;

public static class InvoiceTaxTreatmentCodes
{
    public const string NotTaxable = "NotTaxable";
    public const string TaxExempt = "TaxExempt";
    public const string SimplifiedTaxation = "SimplifiedTaxation";
    public const string ZeroRated = "ZeroRated";
    public const string Taxable = "Taxable";

    public static string Normalize(string value) => value.Trim().ToUpperInvariant() switch
    {
        "不征税" => NotTaxable,
        "免税" or "TAXEXEMPT" or "TAX-EXEMPT" => TaxExempt,
        "简易计税" => SimplifiedTaxation,
        "零税率" or "ZERORATED" or "ZERO-RATED" => ZeroRated,
        "应税" => Taxable,
        _ => value.Trim()
    };

    public static string GetDisplayLabel(string code) => code switch
    {
        NotTaxable => "Not taxable",
        TaxExempt => "Tax exempt",
        SimplifiedTaxation => "Simplified taxation",
        ZeroRated => "Zero-rated",
        Taxable => "Taxable",
        _ => code
    };
}
