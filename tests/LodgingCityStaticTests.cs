namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class LodgingCityStaticTests
{
    private static readonly string Root = Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "src", "Aiursoft.EmployeeCenter");

    [TestMethod]
    public void DetailsUsesAccessibleComboboxAndSingleScript()
    {
        var view = File.ReadAllText(Path.Combine(Root, "Views", "ExpenseClaims", "Details.cshtml"));
        StringAssert.Contains(view, "data-lodging-city-combobox");
        StringAssert.Contains(view, "role=\"combobox\"");
        StringAssert.Contains(view, "aria-autocomplete=\"list\"");
        StringAssert.Contains(view, "aria-controls=\"lodging-city-listbox\"");
        StringAssert.Contains(view, "name=\"LodgingCityCode\"");
        StringAssert.Contains(view, "Pending normalization");
        Assert.AreEqual(1, Regex.Matches(view, "scripts/lodging-city-combobox\\.js").Count);
        Assert.AreEqual(1, Regex.Matches(view, "name=\\\"City\\\"").Count);
    }
}
