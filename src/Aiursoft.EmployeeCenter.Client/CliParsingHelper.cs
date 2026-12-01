using System.Globalization;
using Aiursoft.EmployeeCenter.SDK;

namespace Aiursoft.EmployeeCenter.Client;

internal static class CliParsingHelper
{
    public static DateTime ParseUtcDateTime(string value, string optionName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{optionName} cannot be empty.");
        }

        if (DateTime.TryParse(
                value.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }

        throw new ArgumentException(
            $"Invalid date/time '{value}' for {optionName}. Use ISO 8601 format such as 2026-12-01 or 2026-12-01T08:00:00Z.");
    }

    public static DateTime? ParseOptionalUtcDateTime(string? value, string optionName) =>
        string.IsNullOrWhiteSpace(value) ? null : ParseUtcDateTime(value, optionName);

    public static DateTime ParseTargetMonth(string value, string optionName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{optionName} cannot be empty.");
        }

        var trimmed = value.Trim();
        if (DateTime.TryParseExact(
                trimmed,
                ["yyyy-MM", "yyyy-M"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var monthOnly))
        {
            return new DateTime(monthOnly.Year, monthOnly.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        var full = ParseUtcDateTime(trimmed, optionName);
        return new DateTime(full.Year, full.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    public static async Task<string?> ResolveUploadedPathAsync(
        EmployeeCenterApiClient client,
        string purpose,
        string? localFilePath,
        string? explicitRemotePath,
        string? currentRemotePath = null,
        bool clear = false)
    {
        if (!string.IsNullOrWhiteSpace(localFilePath) && !string.IsNullOrWhiteSpace(explicitRemotePath))
        {
            throw new ArgumentException($"Specify either a local file upload or a remote path for '{purpose}', not both.");
        }

        if (clear && (!string.IsNullOrWhiteSpace(localFilePath) || !string.IsNullOrWhiteSpace(explicitRemotePath)))
        {
            throw new ArgumentException($"Cannot clear '{purpose}' while also supplying a new file or path.");
        }

        if (clear)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(localFilePath))
        {
            if (!File.Exists(localFilePath))
            {
                throw new ArgumentException($"Local file does not exist: {localFilePath}");
            }

            await using var stream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var uploaded = await client.UploadFileAsync(purpose, stream, Path.GetFileName(localFilePath));
            return uploaded.Path;
        }

        if (!string.IsNullOrWhiteSpace(explicitRemotePath))
        {
            return explicitRemotePath.Trim();
        }

        return currentRemotePath;
    }

    public static string FmtDecimal(decimal value) =>
        value.ToString("N2", CultureInfo.InvariantCulture);

    public static string FmtDate(DateTime value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string FmtDateTime(DateTime value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static string FmtYearMonth(DateTime value) =>
        value.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static string FmtInt(int value) =>
        value.ToString(CultureInfo.InvariantCulture);
}
