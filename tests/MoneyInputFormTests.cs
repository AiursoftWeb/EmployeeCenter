namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class MoneyInputFormTests
{
    private static readonly string RepositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    private static readonly string ViewsRoot = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Views");

    [TestMethod]
    public void GlobalLayoutLoadsReusableMoneyScriptExactlyOnce()
    {
        var viewStart = Read("_ViewStart.cshtml");
        var layout = Read("Shared/_EmployeeCenterLayout.cshtml");
        StringAssert.Contains(viewStart, "_EmployeeCenterLayout.cshtml");
        Assert.AreEqual(1, Regex.Matches(layout, "scripts/money-input\\.js").Count);
        StringAssert.Contains(layout, "<vc:currency-metadata />");
        Assert.IsTrue(layout.IndexOf("<vc:currency-metadata />", StringComparison.Ordinal) < layout.IndexOf("RenderSectionAsync(\"scripts\")", StringComparison.Ordinal));
        Assert.IsTrue(layout.IndexOf("scripts/money-input.js", StringComparison.Ordinal) < layout.IndexOf("RenderSectionAsync(\"scripts\")", StringComparison.Ordinal));
        Assert.IsTrue(File.Exists(Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "wwwroot", "scripts", "money-input.js")));
    }

    [TestMethod]
    public void InventoriedMonetaryInputsAreExplicitlyMarked()
    {
        var cases = new Dictionary<string, string[]>
        {
            ["Reimbursement/Create.cshtml"] = ["asp-for=\"Amount\""],
            ["ExpenseClaims/Details.cshtml"] = ["name=\"OriginalAmount\""],
            ["ExpenseRules/Index.cshtml"] = ["name=\"LimitAmount\""],
            ["ProjectManagement/Create.cshtml"] = ["asp-for=\"BudgetAmount\""],
            ["ProjectFinance/Index.cshtml"] = ["name=\"Amount\""],
            ["SalesContracts/Create.cshtml"] = ["asp-for=\"ContractAmount\""],
            ["SalesContracts/Details.cshtml"] = ["name=\"PlannedAmount\""],
            ["Billing/CreateApplication.cshtml"] = ["asp-for=\"RequestedAmount\""],
            ["PurchaseContracts/Create.cshtml"] = ["asp-for=\"ContractAmount\""],
            ["PurchaseOrders/Details.cshtml"] = ["name=\"UnitPrice\""],
            ["Payments/Create.cshtml"] = ["asp-for=\"Amount\""],
            ["Payments/CreateForPayable.cshtml"] = ["asp-for=\"Amount\""],
            ["Receipts/Create.cshtml"] = ["asp-for=\"Amount\""],
            ["Receipts/Details.cshtml"] = ["name=\"Amount\""],
            ["Ledger/CreateTransaction.cshtml"] = ["asp-for=\"Amount\""],
            ["Ledger/EditTransaction.cshtml"] = ["asp-for=\"Amount\""],
            ["CollectionChannels/Create.cshtml"] = ["asp-for=\"ReferenceAmount\""],
            ["CollectionRecords/Create.cshtml"] = ["asp-for=\"ExpectedAmount\"", "asp-for=\"ActualAmount\""],
            ["Assets/Create.cshtml"] = ["asp-for=\"PurchasePrice\""],
            ["IntangibleAssets/Create.cshtml"] = ["asp-for=\"PurchasePrice\""],
            ["Invoice/Create.cshtml"] = ["asp-for=\"Items[i].UnitPrice\"", "asp-for=\"Tax\""],
            ["Users/Create.cshtml"] = ["asp-for=\"BaseSalary\""],
            ["ManagePayroll/Create.cshtml"] = ["asp-for=\"JobSalary\"", "asp-for=\"OtherAllowances\"", "asp-for=\"PersonalIncomeTax\""]
        };
        foreach (var (relative, fields) in cases)
        {
            var text = Read(relative);
            foreach (var field in fields)
            {
                var tag = Regex.Match(text, $"<input(?=[^>]*{Regex.Escape(field)})[^>]*>").Value;
                Assert.IsFalse(string.IsNullOrEmpty(tag), $"{relative}: missing {field}");
                StringAssert.Contains(tag, "data-money-input", $"{relative}: {field} must use money input.");
            }
        }
    }

    [TestMethod]
    public void ExpenseCategoryFormIsExternalScopedAndLoadedOnce()
    {
        var view = Read("ExpenseClaims/Details.cshtml");
        var scriptPath = Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "wwwroot", "scripts", "expense-category-form.js");
        Assert.AreEqual(1, Regex.Matches(view, "scripts/expense-category-form\\.js").Count);
        StringAssert.Contains(view, "data-expense-category-form");
        foreach (var category in new[] { "PrivateCar", "Fuel", "Toll", "Parking", "Lodging", "Meal", "RideHailing", "ProjectPurchase" })
            Assert.AreEqual(1, Regex.Matches(view, $"data-expense-category-section=\"{category}\"").Count);
        StringAssert.Contains(view, "<option value=\"\">@FinanceLocalizer[\"-- Select Category --\"]</option>");
        Assert.IsTrue(File.Exists(scriptPath));
        var script = File.ReadAllText(scriptPath);
        StringAssert.Contains(script, "module.exports");
        StringAssert.Contains(script, "() => api.init()");
        StringAssert.Contains(script, "BigInt");
        StringAssert.Contains(script, "control.disabled = !active");
        StringAssert.Contains(view, "name=\"PaymentSource\"");
        StringAssert.Contains(view, "-- Select Payment Source --");
        Assert.AreEqual(1, Regex.Matches(view, "value=\"@ExpensePaymentSourceCodes.EmployeePersonalAdvance\"").Count);
        Assert.AreEqual(1, Regex.Matches(view, "value=\"@ExpensePaymentSourceCodes.CompanyBankTransfer\"").Count);
        Assert.IsFalse(view.Contains("name=\"PaymentMethod\""));
        Assert.IsFalse(view.Contains("name=\"PaidById\""));
        Assert.IsFalse(view.Contains("value=\"Procurement\""));
        Assert.IsFalse(view.Contains("name=\"FuelTaxRatePercent\""));
        Assert.IsFalse(view.Contains("name=\"TripStartedAt\""));
        Assert.IsFalse(view.Contains("name=\"TripEndedAt\""));
        Assert.IsFalse(view.Contains("name=\"RideHailingDistanceKm\""));
        StringAssert.Contains(view, "name=\"DiningLocation\"");
        StringAssert.Contains(view, "@ExpenseMealNatureCodes.ClientBusinessMeal");
        StringAssert.Contains(view, "@FinanceLocalizer[\"Seller / Payee\"]");
        StringAssert.Contains(File.ReadAllText(Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "Views", "ExpenseRules", "Index.cshtml")), "<select name=\"CategoryCode\" required class=\"form-select\">");
        StringAssert.Contains(view, "Paid personally by the claim submitter; included in employee reimbursement.");
        StringAssert.Contains(view, "Already paid by the company; recorded as project cost and excluded from employee reimbursement.");
    }

    [TestMethod]
    public void NonMoneyNumericInputsAreNotMarked()
    {
        var cases = new Dictionary<string, string[]>
        {
            ["SalesContracts/Create.cshtml"] = ["asp-for=\"TaxRate\""],
            ["Invoice/Create.cshtml"] = ["asp-for=\"Items[i].Quantity\""],
            ["PurchaseOrders/Details.cshtml"] = ["name=\"Quantity\""],
            ["ProjectManagement/EditNode.cshtml"] = ["asp-for=\"ProgressWeight\""],
            ["CurrencyManagement/Index.cshtml"] = ["name=\"DecimalPlaces\"", "name=\"Rate\""],
            ["ExpenseClaims/Details.cshtml"] = ["name=\"AttendeeCount\"", "name=\"PrivateCarDistanceKm\"", "name=\"RatePerKm\"", "name=\"FuelDistanceKm\""],
            ["WeeklyReport/Edit.cshtml"] = ["id=\"new-project-hours\""]
        };
        foreach (var (relative, fields) in cases)
        {
            var text = Read(relative);
            foreach (var field in fields)
            {
                var tag = Regex.Match(text, $"<input(?=[^>]*{Regex.Escape(field)})[^>]*>").Value;
                Assert.IsFalse(string.IsNullOrEmpty(tag), $"{relative}: missing {field}");
                Assert.IsFalse(tag.Contains("data-money-input"), $"{relative}: {field} is not money.");
            }
        }
    }

    [TestMethod]
    public void LegacyCollectionInputsAlwaysUseFixedCentPrecision()
    {
        foreach (var relative in new[]
                 {
                     "CollectionChannels/Create.cshtml", "CollectionChannels/Edit.cshtml",
                     "CollectionRecords/Create.cshtml", "CollectionRecords/Edit.cshtml"
                 })
        {
            var text = Read(relative);
            foreach (Match input in Regex.Matches(text, "<input(?=[^>]*data-money-input)[^>]*>"))
                StringAssert.Contains(input.Value, "data-money-decimals=\"2\"", $"{relative} must remain fixed cents.");
        }
    }

    [TestMethod]
    public void DynamicInvoiceMoneyRowsAreEnhancedAndInvariantMarked()
    {
        var invoice = Read("Invoice/Create.cshtml");
        StringAssert.Contains(invoice, "Items[${itemIndex}].UnitPrice");
        StringAssert.Contains(invoice, "data-money-input");
        StringAssert.Contains(invoice, "EmployeeCenterMoney.init(document.getElementById('itemsTable'))");
        var script = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "Aiursoft.EmployeeCenter", "wwwroot", "scripts", "money-input.js"));
        StringAssert.Contains(script, "marker.name = \"__Invariant\"");
        StringAssert.Contains(script, "MutationObserver");
        StringAssert.Contains(script, "data-money-confirm-calculated");
        StringAssert.Contains(script, "confirmationItems(form)");
        StringAssert.Contains(script, "$.validator.addMethod(\"moneyvalue\"");
        StringAssert.Contains(script, "reformat: false, partial: false");
        Assert.AreEqual(2, Regex.Matches(script, "typeof form.requestSubmit === \\\"function\\\"").Count);
        StringAssert.Contains(script, "else form.submit()");
    }

    [TestMethod]
    public void PayrollScriptsDependOnLoadedMoneyApiAndAttachCriticalHandlers()
    {
        foreach (var relative in new[] { "ManagePayroll/Create.cshtml", "ManagePayroll/Edit.cshtml" })
        {
            var text = Read(relative);
            StringAssert.Contains(text, "EmployeeCenterMoney.parse");
            StringAssert.Contains(text, "querySelectorAll('.calc-trigger')");
            StringAssert.Contains(text, "getElementById('submitButton').addEventListener");
            StringAssert.Contains(text, "getElementById('finalConfirmButton').addEventListener");
            StringAssert.Contains(text, "typeof form.requestSubmit === 'function'");
            StringAssert.Contains(text, "else form.submit()");
        }
    }

    [TestMethod]
    public void IssuedSalesInvoiceBatchSubmitsEvidenceNotInvoiceAmounts()
    {
        var view = Read("Billing/ApplicationDetails.cshtml");
        var form = Regex.Match(view, "<form(?=[^>]*id=\"queue-issued-sales-invoice-form\")[^>]*>.*?</form>", RegexOptions.Singleline).Value;
        Assert.IsFalse(string.IsNullOrEmpty(form));
        StringAssert.Contains(form, "asp-action=\"QueueIssuedSalesInvoice\"");
        StringAssert.Contains(form, "name=\"ApplicationId\"");
        StringAssert.Contains(form, "type=\"file\" accept=\".pdf,.ofd,application/pdf\"");
        StringAssert.Contains(form, "multiple required");
        StringAssert.Contains(form, "id=\"issued-invoice-file-inputs\"");
        StringAssert.Contains(form, "id=\"queue-issued-sales-invoice\" class=\"btn btn-success w-100\" disabled");
        StringAssert.Contains(view, "`Files[${index}].StoragePath`, result.Path");
        StringAssert.Contains(view, "`Files[${index}].OriginalFileName`, files[index].name");
        Assert.IsFalse(Regex.IsMatch(view, "(?:name|asp-for)=\"(?:InvoiceNo|Currency|GrossAmount|NetAmount|TaxAmount|TaxRate)\""));
        Assert.IsFalse(form.Contains("data-money-input", StringComparison.Ordinal));
    }

    [TestMethod]
    public void HighRiskFormsRequireConfirmationAndLowRiskFormDoesNot()
    {
        foreach (var relative in new[]
                 {
                     "SalesContracts/Create.cshtml", "ProjectFinance/Index.cshtml", "PurchaseContracts/Create.cshtml",
                     "PurchaseOrders/Details.cshtml", "Payments/Create.cshtml", "Payments/CreateForPayable.cshtml",
                     "Receipts/Create.cshtml", "Ledger/CreateTransaction.cshtml",
                     "ExpenseClaims/Details.cshtml"
                 })
            StringAssert.Contains(Read(relative), "data-money-confirm", $"{relative} is high-risk.");

        Assert.IsFalse(Read("CollectionChannels/Create.cshtml").Contains("data-money-confirm"));
    }

    [TestMethod]
    public void BillingApplicationAmountEditorRequiresConfirmation()
    {
        var applicationEditor = Read("Billing/CreateApplication.cshtml");
        var applicationForm = Regex.Match(applicationEditor,
            "<form(?=[^>]*asp-action=\"@\\(Model\\.IsNew \\? \"CreateApplication\" : \"EditApplication\"\\)\")[^>]*>.*?</form>",
            RegexOptions.Singleline).Value;
        Assert.IsFalse(string.IsNullOrEmpty(applicationForm));
        Assert.IsTrue(Regex.IsMatch(applicationForm, "^<form[^>]*\\sdata-money-confirm(?=\\s|>)"),
            "The billing application amount form must require confirmation.");
        StringAssert.Contains(applicationForm, "data-money-confirm-reference=\"SalesContractId\"");
        var requestedAmount = Regex.Match(applicationForm, "<input(?=[^>]*asp-for=\"RequestedAmount\")[^>]*>").Value;
        StringAssert.Contains(requestedAmount, "data-money-input");
        StringAssert.Contains(requestedAmount, "data-currency-source=\"SalesContractId\"");
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(ViewsRoot, relative));
}
