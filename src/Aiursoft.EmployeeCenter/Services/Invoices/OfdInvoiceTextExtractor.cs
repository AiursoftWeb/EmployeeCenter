using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Aiursoft.EmployeeCenter.Services.FileStorage;

namespace Aiursoft.EmployeeCenter.Services.Invoices;

public static class OfdInvoiceTextExtractor
{
    public static async Task<OcrRecognitionResult> ExtractAsync(
        Stream source,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        await OfdContainerValidator.ValidateAsync(source, cancellationToken);
        source.Position = 0;
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var pageEntries = archive.Entries
            .Where(entry => entry.FullName.StartsWith("Doc_", StringComparison.OrdinalIgnoreCase) &&
                            entry.FullName.Contains("/Pages/", StringComparison.OrdinalIgnoreCase) &&
                            entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.FullName, StringComparer.Ordinal)
            .ToArray();
        if (pageEntries.Length == 0)
            throw new InvalidDataException("The OFD invoice contains no page content.");

        var items = new List<OcrResultItem>();
        for (var index = 0; index < pageEntries.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = await ReadPageTextAsync(pageEntries[index], cancellationToken);
            if (!string.IsNullOrWhiteSpace(text))
            {
                items.Add(new OcrResultItem
                {
                    Text = text,
                    Confidence = 1,
                    PageNum = index + 1
                });
            }
        }
        if (items.Count == 0)
            throw new InvalidDataException("The OFD invoice contains no extractable text.");

        var plainText = string.Join("\n", items.Select(item => item.Text));
        return new OcrRecognitionResult(
            $$"""{"status":"ok","source":"ofd","fileName":{{System.Text.Json.JsonSerializer.Serialize(fileName)}},"results":{{System.Text.Json.JsonSerializer.Serialize(items)}}}""",
            plainText,
            items);
    }

    private static async Task<string> ReadPageTextAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        await using var stream = entry.Open();
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken);
        var textObjects = document
            .Descendants()
            .Where(element => element.Name.LocalName == "TextObject")
            .Select(element => new
            {
                Text = string.Concat(element.Descendants()
                    .Where(descendant => descendant.Name.LocalName == "TextCode")
                    .Select(descendant => descendant.Value.Trim())),
                Boundary = element.Attribute("Boundary")?.Value
            })
            .Where(value => !string.IsNullOrWhiteSpace(value.Text))
            .ToArray();
        var labels = textObjects.Where(value => value.Boundary is { Length: > 0 } && value.Boundary != "0 0 210 297")
            .Select(value => value.Text).ToArray();
        var values = textObjects.Where(value => value.Boundary == "0 0 210 297")
            .Select(value => value.Text).ToArray();
        return string.Join("\n", values.Length == 0
            ? textObjects.Select(value => value.Text)
            : MapInvoiceValues(values).Concat(labels));
    }

    private static IReadOnlyList<string> MapInvoiceValues(IReadOnlyList<string> values)
    {
        if (values.Count < 6) return values;
        return new[]
        {
            $"购买方纳税人识别号：{values[0]}",
            $"销售方纳税人识别号：{values[1]}",
            $"购买方名称：{values[2]}",
            $"销售方名称：{values[3]}",
            $"发票号码：{values[4]}",
            $"开票日期：{values[5]}",
            values.Count >= 17 ? $"价税合计（小写）：{values[16]}" : string.Empty,
            "币种：CNY"
        }.Where(value => !string.IsNullOrWhiteSpace(value)).Concat(values.Skip(6)).ToArray();
    }
}
