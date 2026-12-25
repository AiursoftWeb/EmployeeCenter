using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.Invoices;

public static partial class InvoiceCandidateParser
{
    public static IReadOnlyList<InvoiceExtractionCandidate> Parse(Guid extractionId, string? plainText, decimal confidence) =>
        Parse(extractionId, string.IsNullOrWhiteSpace(plainText) ? [] : [new OcrResultItem { Text = plainText, Confidence = (double)confidence }]);

    public static IReadOnlyList<InvoiceExtractionCandidate> Parse(Guid extractionId, IReadOnlyList<OcrResultItem> items)
    {
        var plainText = string.Join("\n", items.Select(item => item.Text));
        if (string.IsNullOrWhiteSpace(plainText)) return [];
        var candidates = new List<InvoiceExtractionCandidate>();
        AddText(InvoiceCandidateField.InvoiceNumber, InvoiceNumberRegex().Match(plainText), 1);
        AddText(InvoiceCandidateField.InvoiceCode, InvoiceCodeRegex().Match(plainText), 1);
        AddDocumentType();
        AddText(InvoiceCandidateField.SellerTaxIdentifier, SellerTaxRegex().Match(plainText), 1);
        AddText(InvoiceCandidateField.SellerTaxIdentifier, SellerSectionTaxRegex().Match(plainText), 1);
        AddText(InvoiceCandidateField.BuyerTaxIdentifier, BuyerTaxRegex().Match(plainText), 1);
        AddText(InvoiceCandidateField.SellerName, SellerNameRegex().Match(plainText), 1);
        AddText(InvoiceCandidateField.SellerName, SellerSectionNameRegex().Match(plainText), 1);
        AddText(InvoiceCandidateField.SellerName, SellerSectionPlainNameRegex().Match(plainText), 1);
        AddDate(IssueDateRegex().Match(plainText));
        AddAmount(InvoiceCandidateField.GrossAmount, GrossAmountRegex().Match(plainText));
        AddAmount(InvoiceCandidateField.NetAmount, NetAmountRegex().Match(plainText));
        AddAmount(InvoiceCandidateField.TaxAmount, TaxAmountRegex().Match(plainText));
        AddTaxRate(TaxRateRegex().Match(plainText));
        var taxTreatment = TaxTreatmentRegex().Match(plainText);
        AddTaxTreatment(taxTreatment.Success ? taxTreatment : TaxTreatmentFallbackRegex().Match(plainText));
        var currency = CurrencyRegex().Match(plainText);
        if (currency.Success)
        {
            var normalized = NormalizeCurrency(currency.Groups[1].Value);
            Add(InvoiceCandidateField.Currency, currency.Groups[1].Value, normalized, null, null, currency.Groups[1].Index);
        }
        else if (HkdSymbolRegex().Match(plainText) is { Success: true } hkdSymbol)
        {
            Add(InvoiceCandidateField.Currency, "HKD", "HKD", null, null, hkdSymbol.Index);
        }
        else if (CnySymbolRegex().Match(plainText) is { Success: true } cnySymbol)
        {
            Add(InvoiceCandidateField.Currency, "CNY", "CNY", null, null, cnySymbol.Index);
        }
        return candidates;

        void AddDocumentType()
        {
            var match = ElectronicInvoiceRegex().Match(plainText);
            var type = InvoiceDocumentType.Electronic;
            if (!match.Success)
            {
                match = VatSpecialRegex().Match(plainText);
                type = InvoiceDocumentType.VatSpecial;
            }
            if (!match.Success)
            {
                match = VatGeneralRegex().Match(plainText);
                type = InvoiceDocumentType.VatGeneral;
            }
            if (match.Success) Add(InvoiceCandidateField.DocumentType, match.Value, type.ToString(), null, null, match.Index);
        }
        void AddText(InvoiceCandidateField field, Match match, int group)
        {
            if (!match.Success) return;
            var raw = match.Groups[group].Value.Trim();
            Add(field, raw, NormalizeCompact(raw), null, null, match.Groups[group].Index);
        }
        void AddDate(Match match)
        {
            if (!match.Success) return;
            var raw = match.Groups[1].Value;
            if (DateTime.TryParse(raw.Replace('年', '-').Replace('月', '-').Replace("日", string.Empty), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                Add(InvoiceCandidateField.IssueDate, raw, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), date.Date, null, match.Groups[1].Index);
        }
        void AddAmount(InvoiceCandidateField field, Match match)
        {
            if (!match.Success) return;
            var raw = match.Groups[1].Value.Replace(",", string.Empty);
            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                Add(field, match.Groups[1].Value, amount.ToString(CultureInfo.InvariantCulture), null, amount, match.Groups[1].Index);
        }
        void AddTaxRate(Match match)
        {
            if (!match.Success) return;
            var raw = match.Groups[1].Value.Replace("%", string.Empty);
            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var percentage) && percentage is >= 0 and <= 100)
                Add(InvoiceCandidateField.TaxRate, match.Groups[1].Value, (percentage / 100m).ToString(CultureInfo.InvariantCulture), null, percentage / 100m, match.Groups[1].Index);
        }
        void AddTaxTreatment(Match match)
        {
            if (!match.Success) return;
            var raw = match.Groups[1].Value.Trim();
            Add(InvoiceCandidateField.TaxTreatment, raw, InvoiceTaxTreatmentCodes.Normalize(raw), null, null, match.Groups[1].Index);
        }
        void Add(InvoiceCandidateField field, string raw, string? normalized, DateTime? date, decimal? amount, int? offset)
        {
            if (raw.Length is 0 or > 500 || candidates.Any(value => value.Field == field)) return;
            var source = offset.HasValue ? LocateSource(items, plainText, offset.Value) : null;
            candidates.Add(new InvoiceExtractionCandidate
            {
                DocumentExtractionId = extractionId, Field = field, RawValue = raw,
                NormalizedValue = normalized, DateValue = date, DecimalValue = amount,
                Confidence = source?.Confidence ?? 0m,
                Source = source == null ? "OCR:unattributed" : $"OCR:page{source.PageNumber}:text@{offset}",
                PageNumber = source?.PageNumber
            });
        }
    }

    private sealed record OcrSource(decimal Confidence, int? PageNumber);

    private static OcrSource? LocateSource(IReadOnlyList<OcrResultItem> items, string plainText, int offset)
    {
        var position = 0;
        foreach (var item in items)
        {
            var text = item.Text ?? string.Empty;
            var end = position + text.Length;
            if (offset >= position && offset <= end)
                return new OcrSource(decimal.Round((decimal)item.Confidence, 6), item.PageNum > 0 ? item.PageNum : null);
            position = end + 1;
        }
        return null;
    }

    private static string NormalizeCompact(string value) => new(value.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    private static string NormalizeCurrency(string value) => value.Trim().ToUpperInvariant() switch { "RMB" => "CNY", _ => value.Trim().ToUpperInvariant() };

    [GeneratedRegex(@"(?im)(?:invoice\s*(?:no\.?|number)|发票号码|发票号|票号)\s*[:：#]?\s*([A-Z0-9\-\.]{3,100})", RegexOptions.CultureInvariant)] private static partial Regex InvoiceNumberRegex();
    [GeneratedRegex(@"(?im)(?:invoice\s*code|发票代码)\s*[:：#]?\s*([A-Z0-9\-\.]{3,50})", RegexOptions.CultureInvariant)] private static partial Regex InvoiceCodeRegex();
    [GeneratedRegex(@"(?im)(?:seller\s*(?:tax\s*)?(?:id|identifier)|销售方(?:名称)?\s*(?:纳税人识别号|统一社会信用代码|税号)|销售方纳税人识别号)\s*[:：#]?\s*([A-Z0-9\-]{5,100})", RegexOptions.CultureInvariant)] private static partial Regex SellerTaxRegex();
    [GeneratedRegex(@"(?is)销售方(?:信息)?[\s\S]{0,300}?(?:纳税人识别号|统一社会信用代码|税号)\s*[:：#]?\s*([A-Z0-9\-]{5,100})", RegexOptions.CultureInvariant)] private static partial Regex SellerSectionTaxRegex();
    [GeneratedRegex(@"(?im)(?:buyer\s*(?:tax\s*)?(?:id|identifier)|购买方(?:名称)?\s*(?:纳税人识别号|统一社会信用代码|税号))\s*[:：#]?\s*([A-Z0-9\-]{5,100})", RegexOptions.CultureInvariant)] private static partial Regex BuyerTaxRegex();
    [GeneratedRegex(@"(?im)(?:seller\s*(?:name)?|销售方名称)\s*[:：]\s*([^\r\n]{2,200})", RegexOptions.CultureInvariant)] private static partial Regex SellerNameRegex();
    [GeneratedRegex(@"(?is)销售方(?:信息)?[\s\r\n]*(?:名称|name)\s*[:：]\s*([^\r\n]{2,200})", RegexOptions.CultureInvariant)] private static partial Regex SellerSectionNameRegex();
    [GeneratedRegex(@"(?im)销售方(?:信息)?\s*[\r\n]+\s*([^\r\n:：]{2,200})", RegexOptions.CultureInvariant)] private static partial Regex SellerSectionPlainNameRegex();
    [GeneratedRegex(@"(?im)(?:issue\s*date|开票日期)\s*[:：]?\s*(\d{4}[-年/.]\d{1,2}[-月/.]\d{1,2}日?)", RegexOptions.CultureInvariant)] private static partial Regex IssueDateRegex();
    [GeneratedRegex(@"(?is)(?:gross\s*amount|total\s*amount|价\s*税\s*合\s*计)[\s\S]{0,80}?(?:[¥￥]\s*)?([0-9][0-9,]*(?:\.[0-9]{1,4})?)", RegexOptions.CultureInvariant)] private static partial Regex GrossAmountRegex();
    [GeneratedRegex(@"(?is)(?:net\s*amount|不\s*含\s*税\s*(?:金\s*额)?|金\s*额)[\s\S]{0,40}?(?:[¥￥]\s*)?([0-9][0-9,]*(?:\.[0-9]{1,4})?)", RegexOptions.CultureInvariant)] private static partial Regex NetAmountRegex();
    [GeneratedRegex(@"(?is)(?:tax\s*amount|税\s*额)[\s\S]{0,40}?(?:[¥￥]\s*)?([0-9][0-9,]*(?:\.[0-9]{1,4})?)", RegexOptions.CultureInvariant)] private static partial Regex TaxAmountRegex();
    [GeneratedRegex(@"(?im)(?:tax\s*rate|税\s*率(?:\s*/\s*征收率)?|征收率)\s*[:：]?\s*([0-9]{1,3}(?:\.[0-9]{1,4})?\s*%)", RegexOptions.CultureInvariant)] private static partial Regex TaxRateRegex();
    [GeneratedRegex(@"(?im)(?:tax\s*treatment|税\s*收\s*处\s*理|征税方式|税务处理)\s*[:：]?\s*(不征税|免税|简易计税|零税率|应税|tax[ -]?exempt|zero[ -]?rated)", RegexOptions.CultureInvariant)] private static partial Regex TaxTreatmentRegex();
    [GeneratedRegex(@"(?im)(不征税|免税|简易计税|零税率|tax[ -]?exempt|zero[ -]?rated)", RegexOptions.CultureInvariant)] private static partial Regex TaxTreatmentFallbackRegex();
    [GeneratedRegex(@"(?im)(?:currency|币种)\s*[:：]\s*(CNY|RMB|USD|EUR|GBP|JPY|HKD)", RegexOptions.CultureInvariant)] private static partial Regex CurrencyRegex();
    [GeneratedRegex(@"[¥￥]|人民币", RegexOptions.CultureInvariant)] private static partial Regex CnySymbolRegex();
    [GeneratedRegex(@"(?:HK\$|港币|港幣)", RegexOptions.CultureInvariant)] private static partial Regex HkdSymbolRegex();
    [GeneratedRegex(@"(?i)electronic\s*invoice|电子(?:普通)?发票", RegexOptions.CultureInvariant)] private static partial Regex ElectronicInvoiceRegex();
    [GeneratedRegex(@"(?i)vat\s*special|增值税专用发票", RegexOptions.CultureInvariant)] private static partial Regex VatSpecialRegex();
    [GeneratedRegex(@"(?i)vat\s*general|增值税普通发票|普通发票", RegexOptions.CultureInvariant)] private static partial Regex VatGeneralRegex();
}
