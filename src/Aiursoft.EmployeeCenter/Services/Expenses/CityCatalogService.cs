using System.Text.Json;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public sealed record CityCatalogEntry(
    string Code,
    string Name,
    string Province,
    string Pinyin,
    string Initials,
    string ProvincePinyin,
    IReadOnlyList<string>? Aliases = null)
{
    public string Label => $"{Name} · {Province}";
}

public sealed record CitySearchResult(string Code, string Name, string Province, string Label);

public sealed class CityCatalogService : IScopedDependency
{
    public const int DefaultLimit = 20;
    public const int MaximumLimit = 50;
    private const string ResourceName = "Aiursoft.EmployeeCenter.Data.china-prefecture-cities.json";
    private static readonly IReadOnlyList<CityCatalogEntry> Catalog = LoadCatalog();
    private static readonly IReadOnlyDictionary<string, CityCatalogEntry> ByCode =
        Catalog.ToDictionary(city => city.Code, StringComparer.Ordinal);

    public IReadOnlyList<CityCatalogEntry> Cities => Catalog;

    public CityCatalogEntry? Resolve(string? code)
    {
        var normalized = code?.Trim();
        return normalized != null && ByCode.TryGetValue(normalized, out var city) ? city : null;
    }

    public IReadOnlyList<CitySearchResult> Search(string? query, int limit = DefaultLimit)
    {
        var originalQuery = query?.Trim() ?? string.Empty;
        var normalizedQuery = NormalizeRomanized(originalQuery);
        if (normalizedQuery.Length == 0) return [];

        return Catalog
            .Select(city => new { City = city, Rank = Rank(city, originalQuery, normalizedQuery) })
            .Where(result => result.Rank < int.MaxValue)
            .OrderBy(result => result.Rank)
            .ThenBy(result => NormalizeRomanized(result.City.Initials) == normalizedQuery
                ? NormalizeRomanized(result.City.Pinyin).Length
                : 0)
            .ThenBy(result => result.City.Code, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, MaximumLimit))
            .Select(result => new CitySearchResult(
                result.City.Code, result.City.Name, result.City.Province, result.City.Label))
            .ToList();
    }

    private static int Rank(CityCatalogEntry city, string originalQuery, string normalizedQuery)
    {
        if (city.Code == originalQuery || city.Name == originalQuery) return 0;
        var normalizedName = NormalizeRomanized(city.Name);
        var pinyin = NormalizeRomanized(city.Pinyin);
        var initials = NormalizeRomanized(city.Initials);
        var province = NormalizeRomanized(city.Province);
        var provincePinyin = NormalizeRomanized(city.ProvincePinyin);
        var aliases = (city.Aliases ?? []).Select(NormalizeRomanized).ToList();
        if (aliases.Contains(normalizedQuery, StringComparer.Ordinal)) return 0;
        if (normalizedName.StartsWith(normalizedQuery, StringComparison.Ordinal) ||
            pinyin.StartsWith(normalizedQuery, StringComparison.Ordinal) ||
            aliases.Any(alias => alias.StartsWith(normalizedQuery, StringComparison.Ordinal))) return 10;
        if (initials.StartsWith(normalizedQuery, StringComparison.Ordinal)) return 15 + initials.Length;
        if (normalizedName.Contains(normalizedQuery, StringComparison.Ordinal) ||
            pinyin.Contains(normalizedQuery, StringComparison.Ordinal) ||
            aliases.Any(alias => alias.Contains(normalizedQuery, StringComparison.Ordinal))) return 20;
        if (initials.Contains(normalizedQuery, StringComparison.Ordinal)) return 25 + initials.Length;
        if (province == normalizedQuery || provincePinyin == normalizedQuery) return 30;
        if (province.StartsWith(normalizedQuery, StringComparison.Ordinal) ||
            provincePinyin.StartsWith(normalizedQuery, StringComparison.Ordinal)) return 40;
        if (province.Contains(normalizedQuery, StringComparison.Ordinal) ||
            provincePinyin.Contains(normalizedQuery, StringComparison.Ordinal)) return 50;
        return int.MaxValue;
    }

    internal static string NormalizeRomanized(string value)
    {
        return string.Concat(value.Where(character =>
                !char.IsWhiteSpace(character) && character is not '\'' and not '’' and not '-'))
            .ToLowerInvariant();
    }

    private static IReadOnlyList<CityCatalogEntry> LoadCatalog()
    {
        using var stream = typeof(CityCatalogService).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded city catalog {ResourceName} was not found.");
        return JsonSerializer.Deserialize<List<CityCatalogEntry>>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidOperationException("The embedded city catalog is invalid.");
    }
}
