using Aiursoft.UiStack.Layout;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Localization;

public sealed class FinancePageTitleFilter(IStringLocalizer<FinanceUiResource> localizer) : IResultFilter
{
    internal const string LocalizeTitleKey = "LocalizeFinancePageTitle";

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Controller is Controller controller &&
            controller.ViewData.TryGetValue(LocalizeTitleKey, out var value) && value is string titleKey &&
            context.Result is ViewResult { Model: UiStackLayoutViewModel model })
        {
            model.PageTitle = localizer[titleKey];
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}

public static class FinancePageTitleExtensions
{
    public static TModel LocalizeFinancePageTitle<TModel>(this Controller controller, TModel model, string titleKey)
        where TModel : UiStackLayoutViewModel
    {
        controller.ViewData[FinancePageTitleFilter.LocalizeTitleKey] = titleKey;
        return model;
    }
}
