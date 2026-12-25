using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public sealed record EvidenceFilenameRule(AttachmentCategory Category, IReadOnlyList<string> Keywords);

public static class ExpenseEvidenceFilePolicy
{
    public const long MaximumBytes = 20 * 1024 * 1024;
    public const string InvalidFormat = "Only PDF, OFD, JPG/JPEG, and PNG files are permitted for invoices and supporting evidence.";
    public const string InvalidSize = "Choose a non-empty file no larger than 20 MB.";
    public const string FormatErrorTemplate = "File \"{0}\" (extension: {1}) cannot be uploaded as \"{2}\". Allowed formats: {3}. Replace the file or correct its category; renaming the extension does not convert the file.";
    public const string FileErrorTemplate = "File \"{0}\": {1}";
    public static IReadOnlyList<string> InvoiceExtensions { get; } = Array.AsReadOnly(new[] { ".pdf", ".ofd", ".jpg", ".jpeg", ".png" });
    // Supporting evidence deliberately shares the invoice suffix allow-list. Keep this reference, rather than a copy, so policy cannot drift.
    public static IReadOnlyList<string> SupportingExtensions => InvoiceExtensions;
    public static IReadOnlyList<AttachmentCategory> NewUploadCategories { get; } = Array.AsReadOnly(new[]
    {
        AttachmentCategory.Invoice,
        AttachmentCategory.General,
        AttachmentCategory.TripRecord,
        AttachmentCategory.PaymentRecord,
        AttachmentCategory.Receipt,
        AttachmentCategory.ConsumptionDetail,
        AttachmentCategory.SwiftEvidence,
        AttachmentCategory.PriorApproval,
        AttachmentCategory.Other
    });
    public static IReadOnlyList<EvidenceFilenameRule> FilenameRules { get; } = Array.AsReadOnly(new[]
    {
        new EvidenceFilenameRule(AttachmentCategory.Invoice, Array.AsReadOnly(new[] { "发票", "發票", "invoice" })),
        new EvidenceFilenameRule(AttachmentCategory.TripRecord, Array.AsReadOnly(new[] { "行程报销单", "行程報銷單", "行程单", "行程單", "itinerary", "trip record" })),
        new EvidenceFilenameRule(AttachmentCategory.PaymentRecord, Array.AsReadOnly(new[] { "流水", "银行回单", "銀行回單", "bank statement", "payment record" })),
        new EvidenceFilenameRule(AttachmentCategory.Receipt, Array.AsReadOnly(new[] { "收据", "收據", "receipt" })),
        new EvidenceFilenameRule(AttachmentCategory.ConsumptionDetail, Array.AsReadOnly(new[] { "消费明细", "消費明細", "consumption detail" }))
    });

    public static bool IsAllowedFileName(string? name, AttachmentCategory category) =>
        Enum.IsDefined(category) && !string.IsNullOrWhiteSpace(name) && InvoiceExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static void ValidateNameAndCategory(string name, AttachmentCategory category)
    {
        if (!Enum.IsDefined(category) || !NewUploadCategories.Contains(category) || string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.Any(char.IsControl) ||
            name.Contains('/') || name.Contains('\\'))
            throw new InvalidOperationException(ExpenseItemEvidenceService.InvalidUpload);
        if (!IsAllowedFileName(name, category))
            throw new InvalidOperationException(InvalidFormat);
    }

    public static void ValidateSize(long size)
    {
        if (size is <= 0 or > MaximumBytes) throw new InvalidOperationException(InvalidSize);
    }
}
