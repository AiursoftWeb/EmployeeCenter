using Aiursoft.EmployeeCenter.Entities;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace Aiursoft.EmployeeCenter.TagHelpers;

[HtmlTargetElement("select", Attributes = "data-currency-select")]
public sealed class CurrencyOptionsTagHelper(EmployeeCenterDbContext dbContext) : TagHelper
{
    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var content = await output.GetChildContentAsync();
        var metadata = await dbContext.CurrencyDefinitions.AsNoTracking()
            .ToDictionaryAsync(currency => currency.Code, StringComparer.OrdinalIgnoreCase);
        var html = content.GetContent();
        foreach (var (code, currency) in metadata)
        {
            html = AddMetadata(html, "value", code, currency.DecimalPlaces, currency.Symbol);
            html = AddMetadata(html, "data-currency-code", code, currency.DecimalPlaces, currency.Symbol);
        }
        output.Content.SetHtmlContent(html);
    }

    private static string AddMetadata(string html, string attribute, string code, int decimalPlaces, string symbol)
    {
        var escapedCode = Regex.Escape(System.Net.WebUtility.HtmlEncode(code));
        var pattern = $"(\\b{attribute}=\"{escapedCode}\")(?![^>]*\\bdata-currency-decimals=)";
        var metadata = $"$1 data-currency-decimals=\"{decimalPlaces}\" data-currency-symbol=\"{System.Net.WebUtility.HtmlEncode(symbol)}\"";
        return Regex.Replace(html, pattern, metadata, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
