namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class CurrencyFormTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../src/Aiursoft.EmployeeCenter/Views"));

    [TestMethod]
    public void EditableCurrencyFormsUseControlledSelects()
    {
        var cases = new Dictionary<string, string>
        {
            ["CompanyEntity/Create.cshtml"] = "select asp-for=\"BaseCurrency\"",
            ["CompanyEntity/Edit.cshtml"] = "select asp-for=\"BaseCurrency\"",
            ["ProjectManagement/Create.cshtml"] = "select asp-for=\"Currency\"",
            ["ExpenseClaims/Create.cshtml"] = "select asp-for=\"Currency\"",
            ["ExpenseClaims/Details.cshtml"] = "select name=\"OriginalCurrency\"",
            ["ExpenseRules/Index.cshtml"] = "select name=\"Currency\"",
            ["SalesContracts/Create.cshtml"] = "select asp-for=\"Currency\"",
            ["PurchaseOrders/Create.cshtml"] = "select asp-for=\"Currency\"",
            ["Payments/Create.cshtml"] = "select asp-for=\"Currency\"",
            ["Receipts/Create.cshtml"] = "select asp-for=\"Currency\"",
            ["InvoiceDocuments/Details.cshtml"] = "select name=\"Currency\"",
            ["Ledger/CreateAccount.cshtml"] = "select asp-for=\"Currency\"",
            ["Ledger/EditAccount.cshtml"] = "select asp-for=\"Currency\"",
            ["CollectionChannels/Create.cshtml"] = "select asp-for=\"Currency\"",
            ["CollectionChannels/Edit.cshtml"] = "select asp-for=\"Currency\"",
            ["Invoice/Create.cshtml"] = "select asp-for=\"Currency\""
        };
        foreach (var (relative, marker) in cases)
        {
            var text = File.ReadAllText(Path.Combine(Root, relative));
            StringAssert.Contains(text, marker, $"{relative} must use the controlled currency master.");
        }
    }

    [TestMethod]
    public void PrepaymentCurrencyIsInheritedFromTheProject()
    {
        var text = File.ReadAllText(Path.Combine(Root, "PurchaseContracts/Create.cshtml"));
        StringAssert.Contains(text, "data-currency=\"@item.Currency\"");
        StringAssert.Contains(text, "type=\"hidden\" asp-for=\"Currency\"");
        StringAssert.Contains(text, "data-currency-select disabled");
    }

    [TestMethod]
    public void CurrencyPrecisionIsReadonlyAfterCreation()
    {
        var text = File.ReadAllText(Path.Combine(Root, "CurrencyManagement/Index.cshtml"));
        var editInput = Regex.Match(text, "<input name=\"DecimalPlaces\"[^>]*value=\"@currency.DecimalPlaces\"[^>]*>").Value;
        Assert.IsFalse(string.IsNullOrEmpty(editInput));
        StringAssert.Contains(editInput, "readonly");
    }

    [TestMethod]
    public void ExpenseAndLedgerFormsDoNotPostManualExchangeRates()
    {
        foreach (var relative in new[] { "ExpenseClaims/Details.cshtml", "Ledger/CreateTransaction.cshtml", "Ledger/EditTransaction.cshtml" })
        {
            var text = File.ReadAllText(Path.Combine(Root, relative));
            Assert.IsFalse(text.Contains("asp-for=\"ExchangeRate\"") || text.Contains("name=\"ExchangeRate\""),
                $"{relative} must not accept an exchange-rate override.");
        }
        Assert.IsFalse(File.ReadAllText(Path.Combine(Root, "ExpenseClaims/Details.cshtml")).Contains("name=\"ReimbursableAmount\""));
    }
}
