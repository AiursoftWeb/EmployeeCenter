using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Invoices;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public sealed record SupplierInvoicePdfFields(string InvoiceNumber, DateTime IssueDate, decimal GrossAmount,
    string Seller, string Currency);

public static class SupplierInvoicePdfExtractor
{
    public const string PendingMessage = "PDF text extraction is incomplete or ambiguous. This file remains pending; image-only invoices need a future local OCR phase.";
    public const string UnavailableMessage = "Local pdftotext is unavailable. The invoice remains pending.";
    private const int MaxOutput = 256 * 1024;

    public static SupplierInvoicePdfFields ParseText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxOutput) throw new InvalidOperationException(PendingMessage);
        var candidates = InvoiceCandidateParser.Parse(Guid.Empty, text, 1m);
        var number = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.InvoiceNumber)?.RawValue?.Trim().ToUpperInvariant();
        var date = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.IssueDate)?.DateValue;
        var amount = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.GrossAmount)?.DecimalValue;
        var grossLine = Regex.Match(text, @"(?im)^[^\S\r\n]*(?:gross[ \t]*amount|total[ \t]*amount|价[ \t]*税[ \t]*合[ \t]*计)[ \t]*[:：]?[ \t]*(?:[¥￥][ \t]*)?([0-9][0-9,]*(?:\.[0-9]{1,4})?)[ \t]*$", RegexOptions.CultureInvariant);
        if (!grossLine.Success || !decimal.TryParse(grossLine.Groups[1].Value.Replace(",", ""),
                System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var labeledAmount) ||
            amount != labeledAmount) throw new InvalidOperationException(PendingMessage);
        var sellerMatch = Regex.Match(text,
            @"(?im)^[^\S\r\n]*(?:seller(?:[ \t]+(?:name|legal[ \t]+name))?|vendor(?:[ \t]+name)?|supplier(?:[ \t]+name)?|销售方(?:信息)?[ \t]*(?:名称)?|销方名称)[ \t]*[:：][ \t]*([^\r\n:：]{2,200})[ \t]*$",
            RegexOptions.CultureInvariant);
        if (!sellerMatch.Success)
            sellerMatch = Regex.Match(text,
                @"(?im)^\s*(?:seller\s+name|vendor\s+name|supplier\s+name|销售方名称|销方名称)\s*\r?\n\s*([^\r\n:：]{2,200})\s*$",
                RegexOptions.CultureInvariant);
        var seller = sellerMatch.Success ? sellerMatch.Groups[1].Value.Trim() : null;
        if (sellerMatch.Success && Regex.Matches(text,
                @"(?im)^[^\S\r\n]*(?:seller(?:[ \t]+(?:name|legal[ \t]+name))?|vendor(?:[ \t]+name)?|supplier(?:[ \t]+name)?|销售方(?:信息)?[ \t]*(?:名称)?|销方名称)[ \t]*[:：][ \t]*([^\r\n:：]{2,200})[ \t]*$",
                RegexOptions.CultureInvariant).Cast<Match>().Any(match =>
                !string.Equals(match.Groups[1].Value.Trim(), seller, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Seller name is ambiguous in the PDF text layer. The invoice remains pending.");
        if (string.IsNullOrWhiteSpace(seller) || seller.Length < 2 || seller.Length > 200 ||
            seller.Contains(':') || seller.Contains('：') ||
            seller.StartsWith("buyer", StringComparison.OrdinalIgnoreCase) || seller.StartsWith("购买方", StringComparison.Ordinal) ||
            seller.StartsWith("currency", StringComparison.OrdinalIgnoreCase) || seller.StartsWith("币种", StringComparison.Ordinal))
            throw new InvalidOperationException("Seller name could not be reliably extracted from the PDF text layer. The invoice remains pending.");
        var currency = candidates.FirstOrDefault(c => c.Field == InvoiceCandidateField.Currency)?.NormalizedValue;
        if (string.IsNullOrWhiteSpace(number) || date == null || amount is null or <= 0 || string.IsNullOrWhiteSpace(currency))
            throw new InvalidOperationException(PendingMessage);
        return new SupplierInvoicePdfFields(number, date.Value, amount.Value, seller, currency);
    }

    public static async Task<SupplierInvoicePdfFields> ExtractAsync(string path, CancellationToken cancellationToken = default) =>
        ParseText(await ExtractTextAsync(path, cancellationToken));

    public static async Task<string> ExtractTextAsync(string path, CancellationToken cancellationToken = default)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo("pdftotext")
        {
            ArgumentList = { "-layout", "-enc", "UTF-8", path, "-" },
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            CreateNoWindow = true
        } };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException(UnavailableMessage); }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var stdout = ReadBoundedAsync(process.StandardOutput, timeout.Token);
            var stderr = ReadBoundedAsync(process.StandardError, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var text = await stdout;
            await stderr;
            if (process.ExitCode != 0) throw new InvalidOperationException(PendingMessage);
            return text;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException("Local PDF text extraction timed out. The invoice remains pending."); }
        catch (IOException) { throw new InvalidOperationException(PendingMessage); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken token)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            if (result.Length + count > MaxOutput) throw new IOException("PDF output exceeded limit");
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }
}
