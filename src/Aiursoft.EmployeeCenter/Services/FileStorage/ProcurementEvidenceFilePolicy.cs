namespace Aiursoft.EmployeeCenter.Services.FileStorage;

public static class ProcurementEvidenceFilePolicy
{
    public const string AllowedExtensions = "pdf jpg jpeg png";
    private static readonly HashSet<string> AllowedExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".jpg", ".jpeg", ".png"
    };

    public static bool IsAllowedFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && AllowedExtensionSet.Contains(Path.GetExtension(fileName));

    public static bool IsInlinePreviewable(string? fileName) => IsAllowedFileName(fileName);
}
