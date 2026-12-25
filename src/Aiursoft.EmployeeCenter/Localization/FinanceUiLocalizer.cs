using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Localization;

public sealed partial class FinanceUiLocalizer(IStringLocalizer<FinanceUiResource> localizer)
{
    private static readonly (Regex Pattern, string Key)[] ParameterizedMessages =
    [
        (MinimumAmountPattern(), "Enter an amount of at least {0}."),
        (MaximumAmountPattern(), "Enter an amount no greater than {0}."),
        (SelectOneOwningProjectPattern(), "Select one owning project for expense item #{0} before submitting."),
        (ProjectAccessPattern(), "You no longer have access to project {0}."),
        (ProjectBudgetInsufficientPattern(), "Project {0} budget is insufficient.")
    ];

    public string Format(string message, params object[] arguments) => localizer[message, arguments];

    public string Text(string message)
    {
        var direct = localizer[message];
        if (!direct.ResourceNotFound) return direct;
        foreach (var (pattern, key) in ParameterizedMessages)
        {
            var match = pattern.Match(message);
            if (match.Success) return localizer[key, match.Groups[1].Value];
        }
        return message;
    }

    [GeneratedRegex("^Enter an amount of at least (.+)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex MinimumAmountPattern();

    [GeneratedRegex("^Enter an amount no greater than (.+)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex MaximumAmountPattern();

    [GeneratedRegex("^Select one owning project for expense item #(\\d+) before submitting\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex SelectOneOwningProjectPattern();

    [GeneratedRegex("^You no longer have access to project (.+)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectAccessPattern();

    [GeneratedRegex("^Project (.+) budget is insufficient\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectBudgetInsufficientPattern();
}
