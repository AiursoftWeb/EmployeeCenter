using System.Xml.Linq;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class LocalizationQualityTests
{
    private static readonly string[] CheckedHtmlTags =
    [
        "<span", "</span>", "<a ", "</a>", "<strong", "</strong>", "<code", "</code>"
    ];

    private static readonly Regex PlaceholderRegex = new(@"\{\d+\}", RegexOptions.Compiled);
    private static readonly Regex KanaRegex = new(@"[\u3040-\u30ff]", RegexOptions.Compiled);
    private static readonly Regex HangulRegex = new(@"[\uac00-\ud7af\u1100-\u11ff\u3130-\u318f]", RegexOptions.Compiled);
    private static readonly Regex CjkRegex = new(@"[\u4e00-\u9fff]", RegexOptions.Compiled);
    private static readonly Regex CyrillicRegex = new(@"[\u0400-\u04ff]", RegexOptions.Compiled);
    private static readonly Regex ArabicRegex = new(@"[\u0600-\u06ff]", RegexOptions.Compiled);
    private static readonly Regex ThaiRegex = new(@"[\u0e00-\u0e7f]", RegexOptions.Compiled);
    private static readonly Regex DevanagariRegex = new(@"[\u0900-\u097f]", RegexOptions.Compiled);
    private static readonly Regex GreekRegex = new(@"[\u0370-\u03ff]", RegexOptions.Compiled);
    private static readonly Regex SimplifiedOnlyForJaRegex = new(@"[们这为从个时发对说还给进让无经种题该应驱软网码证统备设启检认闭仅虽并录盘变换]", RegexOptions.Compiled);
    private static readonly Regex SimplifiedOnlyForTcRegex = new(@"[们这为从个时发对会说还给进让将无经种题该应驱软网码证统备设启检认闭仅虽并录盘装随处键业选础运维职报销]", RegexOptions.Compiled);
    private static readonly Regex LatinNonLatinMixedRegex = new(
        @"[A-Za-z][\u0370-\u03ff\u0400-\u04ff\u0621-\u064a\u0900-\u0963\u0966-\u097f\u0e00-\u0e7f\u3040-\u30ff\u4e00-\u9fff\uac00-\ud7af]|[\u0370-\u03ff\u0400-\u04ff\u0621-\u064a\u0900-\u0963\u0966-\u097f\u0e00-\u0e7f\u3040-\u30ff\u4e00-\u9fff\uac00-\ud7af][A-Za-z]",
        RegexOptions.Compiled);

    private static readonly Dictionary<string, (Regex Pattern, string Reason)[]> ForbiddenPatternsByCulture = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh-HK"] =
        [
            (new Regex(@"[喺嘅嚟啲咗唔咩咁嘢冇乜佢撳]|呢[個啲樣度位]|嗰[個啲樣度]|點樣|點解|邊度|鍾意|睇落|同埋|係咪|唔使畀|返嚟|我哋|仲係|藉住|乜嘢嚟架", RegexOptions.Compiled),
                "Colloquial spoken Cantonese particle in formal Hong Kong written Chinese")
        ],
        ["ru-RU"] =
        [
            (new Regex(@"наboarding|видеofile|Оvertime", RegexOptions.Compiled),
                "Known mixed-script corruption in Russian copy")
        ],
        ["ar-SA"] =
        [
            (new Regex(@"علىboarding|시작|登記 사업", RegexOptions.Compiled),
                "Known mixed-script or foreign leak in Arabic copy")
        ],
        ["el-GR"] =
        [
            (new Regex(@"Anαγκ|Anαφορ|Anαζήτ|Untόφακτος|transακτικής|εναUTHΕΝΤΙΚΗΣΗ|αλiadoύ|forkάρετε|Υποφακέloi|Γлоβαλ|часовая|папка", RegexOptions.Compiled),
                "Known mixed-script or Cyrillic corruption in Greek copy")
        ],
        ["hi-IN"] =
        [
            (new Regex(@"रिimbursment", RegexOptions.Compiled),
                "Known mixed-script corruption in Hindi copy")
        ],
        ["uk-UA"] =
        [
            (new Regex(@"Сeria", RegexOptions.Compiled),
                "Known mixed-script corruption in Ukrainian copy")
        ],
        ["nl-NL"] =
        [
            (new Regex(@"gerегистр", RegexOptions.Compiled),
                "Known Cyrillic corruption in Dutch copy")
        ],
        ["hr-HR"] =
        [
            (new Regex(@"banкарne", RegexOptions.Compiled),
                "Known Cyrillic corruption in Croatian copy")
        ]
    };

    private static string FindResourcesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Aiursoft.EmployeeCenter", "Resources");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate src/Aiursoft.EmployeeCenter/Resources.");
    }

    private static string? ExtractCultureFromPath(string filePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        var lastDot = fileName.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= fileName.Length - 1)
        {
            return null;
        }

        return fileName[(lastDot + 1)..];
    }

    private static IEnumerable<(string FilePath, string RelativePath, string Culture, List<(string Key, string Value)> Entries)> EnumerateAllResx()
    {
        var root = FindResourcesRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.resx", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            var culture = ExtractCultureFromPath(file);
            if (string.IsNullOrEmpty(culture))
            {
                continue;
            }

            var doc = XDocument.Load(file);
            var entries = doc.Root?
                .Elements("data")
                .Select(d => (
                    Key: d.Attribute("name")?.Value ?? string.Empty,
                    Value: d.Element("value")?.Value ?? string.Empty))
                .ToList() ?? [];

            yield return (file, Path.GetRelativePath(root, file), culture, entries);
        }
    }

    [TestMethod]
    public void AllResxFilesAreValidXmlWithNoDuplicateOrEmptyKeys()
    {
        var errors = new List<string>();
        var totalFiles = 0;

        foreach (var (_, relativePath, _, entries) in EnumerateAllResx())
        {
            totalFiles++;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (key, value) in entries)
            {
                if (string.IsNullOrEmpty(key))
                {
                    errors.Add($"{relativePath}: empty <data name>");
                    continue;
                }

                if (!seen.Add(key))
                {
                    errors.Add($"{relativePath}: duplicate key '{key}'");
                }

                if (string.IsNullOrWhiteSpace(value))
                {
                    errors.Add($"{relativePath}: empty value for key '{key}'");
                }
            }
        }

        Assert.IsGreaterThan(8000, totalFiles, "Expected to scan all EmployeeCenter .resx files.");
        Assert.IsEmpty(errors, "Invalid .resx entries found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesPreservePlaceholdersAndHtmlTags()
    {
        var errors = new List<string>();

        foreach (var (_, relativePath, _, entries) in EnumerateAllResx())
        {
            foreach (var (key, value) in entries)
            {
                var keyPlaceholders = PlaceholderRegex.Matches(key).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                var valPlaceholders = PlaceholderRegex.Matches(value).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                if (!keyPlaceholders.SequenceEqual(valPlaceholders))
                {
                    errors.Add($"{relativePath}: placeholder mismatch for '{key}' => '{value}'");
                }

                foreach (var tag in CheckedHtmlTags)
                {
                    var keyCount = CountOccurrences(key, tag);
                    var valCount = CountOccurrences(value, tag);
                    if (keyCount != valCount)
                    {
                        errors.Add($"{relativePath}: HTML tag '{tag}' count mismatch for '{key}' => '{value}'");
                    }
                }
            }
        }

        Assert.IsEmpty(errors, "Placeholder or HTML tag mismatches found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesHaveNoCrossScriptLeaks()
    {
        var errors = new List<string>();

        foreach (var (_, relativePath, culture, entries) in EnumerateAllResx())
        {
            foreach (var (key, value) in entries)
            {
                if (!culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                    && !culture.Equals("ja-JP", StringComparison.OrdinalIgnoreCase)
                    && !culture.Equals("ko-KR", StringComparison.OrdinalIgnoreCase)
                    && CjkRegex.IsMatch(value)
                    && !CjkRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: CJK leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ja-JP", StringComparison.OrdinalIgnoreCase) && KanaRegex.IsMatch(value) && !KanaRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Kana leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ko-KR", StringComparison.OrdinalIgnoreCase) && HangulRegex.IsMatch(value) && !HangulRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Hangul leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ru-RU", StringComparison.OrdinalIgnoreCase)
                    && !culture.Equals("uk-UA", StringComparison.OrdinalIgnoreCase)
                    && CyrillicRegex.IsMatch(value)
                    && !CyrillicRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Cyrillic leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ar-SA", StringComparison.OrdinalIgnoreCase) && ArabicRegex.IsMatch(value) && !ArabicRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Arabic leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("th-TH", StringComparison.OrdinalIgnoreCase) && ThaiRegex.IsMatch(value) && !ThaiRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Thai leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("hi-IN", StringComparison.OrdinalIgnoreCase) && DevanagariRegex.IsMatch(value) && !DevanagariRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Devanagari leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("el-GR", StringComparison.OrdinalIgnoreCase) && GreekRegex.IsMatch(value) && !GreekRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Greek leak in '{key}' => '{value}'");
                }

                if ((culture.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)
                     || culture.Equals("zh-HK", StringComparison.OrdinalIgnoreCase))
                    && SimplifiedOnlyForTcRegex.IsMatch(value)
                    && !SimplifiedOnlyForTcRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Simplified Chinese character in '{key}' => '{value}'");
                }

                if (culture.Equals("ja-JP", StringComparison.OrdinalIgnoreCase)
                    && SimplifiedOnlyForJaRegex.IsMatch(value)
                    && !SimplifiedOnlyForJaRegex.IsMatch(key))
                {
                    errors.Add($"{relativePath} [{culture}]: Simplified Chinese character in Japanese '{key}' => '{value}'");
                }
            }
        }

        Assert.IsEmpty(errors, "Cross-script leaks found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesHaveZeroIntraWordMixedScriptTokens()
    {
        var errors = new List<string>();
        var spacingOptionalCultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "zh-CN", "zh-TW", "zh-HK", "ja-JP", "ko-KR", "th-TH"
        };

        foreach (var (_, relativePath, culture, entries) in EnumerateAllResx())
        {
            if (spacingOptionalCultures.Contains(culture))
            {
                continue;
            }

            foreach (var (key, value) in entries)
            {
                if (LatinNonLatinMixedRegex.IsMatch(key))
                {
                    continue;
                }

                var normalized = culture.Equals("ar-SA", StringComparison.OrdinalIgnoreCase)
                    ? Regex.Replace(value, @"(^|\s)[وبفكل](?=[A-Za-z])", "$1")
                    : value;

                if (LatinNonLatinMixedRegex.IsMatch(normalized))
                {
                    errors.Add($"{relativePath} [{culture}]: intra-word mixed script in '{key}' => '{value}'");
                }
            }
        }

        Assert.IsEmpty(errors, "Intra-word mixed-script tokens found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesHaveNoKnownCatastrophicMistranslationsOrCantoneseColloquialisms()
    {
        var errors = new List<string>();

        foreach (var (_, relativePath, culture, entries) in EnumerateAllResx())
        {
            if (!ForbiddenPatternsByCulture.TryGetValue(culture, out var rules))
            {
                continue;
            }

            foreach (var (key, value) in entries)
            {
                foreach (var (pattern, reason) in rules)
                {
                    if (pattern.IsMatch(value))
                    {
                        errors.Add($"{relativePath} [{culture}]: {reason} in '{key}' => '{value}'");
                    }
                }
            }
        }

        Assert.IsEmpty(errors, "Forbidden translation patterns found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllViewLocalizerKeysHaveNoCaseMismatchInResx()
    {
        var viewsRoot = Path.Combine(GetWebProjectRoot(), "Views");
        var resourcesViewsRoot = Path.Combine(GetWebProjectRoot(), "Resources", "Views");
        var localizerCallRegex = new Regex(@"Localizer\[""([^""]+)""", RegexOptions.Compiled);
        var errors = new List<string>();

        foreach (var viewFile in Directory.GetFiles(viewsRoot, "*.cshtml", SearchOption.AllDirectories))
        {
            var relView = Path.GetRelativePath(viewsRoot, viewFile);
            var zhResx = Path.Combine(resourcesViewsRoot, relView[..^7] + ".zh-CN.resx");
            if (!File.Exists(zhResx))
            {
                continue;
            }

            var doc = XDocument.Load(zhResx);
            var keys = doc.Descendants("data")
                .Select(d => d.Attribute("name")?.Value)
                .Where(k => !string.IsNullOrEmpty(k))
                .Cast<string>()
                .ToHashSet(StringComparer.Ordinal);
            var lowerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in keys)
            {
                lowerMap.TryAdd(k, k);
            }

            var content = File.ReadAllText(viewFile);
            foreach (Match m in localizerCallRegex.Matches(content))
            {
                var key = m.Groups[1].Value;
                if (!keys.Contains(key) && lowerMap.TryGetValue(key, out var existingKey))
                {
                    errors.Add($"{relView}: Localizer[\"{key}\"] mismatches resx key \"{existingKey}\"");
                }
            }
        }

        Assert.IsEmpty(errors, "Case-mismatched Localizer keys found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllViewsDoNotShadowDefaultViewLocalizer()
    {
        var viewsRoot = Path.Combine(GetWebProjectRoot(), "Views");
        var shadowRegex = new Regex(@"@inject\s+I(?:Html|String)Localizer<[^>]+>\s+Localizer\b", RegexOptions.Compiled);
        var errors = new List<string>();

        foreach (var viewFile in Directory.GetFiles(viewsRoot, "*.cshtml", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(viewFile);
            if (shadowRegex.IsMatch(content))
            {
                errors.Add(Path.GetRelativePath(viewsRoot, viewFile));
            }
        }

        Assert.IsEmpty(errors, "Views shadowing default IViewLocalizer Localizer found:\n" + string.Join("\n", errors));
    }

    private static string GetWebProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Aiursoft.EmployeeCenter");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/Aiursoft.EmployeeCenter");
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
