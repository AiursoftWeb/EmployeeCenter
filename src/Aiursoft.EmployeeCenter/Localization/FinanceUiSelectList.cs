using System.Globalization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Localization;

public static class FinanceUiSelectList
{
    public static IEnumerable<SelectListItem> ForEnum<TEnum>(IStringLocalizer<FinanceUiResource> localizer)
        where TEnum : struct, Enum => Enum.GetValues<TEnum>().Select(value => new SelectListItem
        {
            Value = Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            Text = localizer[value is ExpenseTransportMode mode ? ExpenseTransportModeLabels.Key(mode) : value.ToString()]
        });
}
