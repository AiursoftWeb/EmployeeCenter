using Microsoft.AspNetCore.Mvc.Filters;

namespace Aiursoft.EmployeeCenter.Localization;

[AttributeUsage(AttributeTargets.Method)]
public sealed class FinancePageTitleAttribute(string titleKey) : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.Controller is Microsoft.AspNetCore.Mvc.Controller controller)
        {
            controller.ViewData[FinancePageTitleFilter.LocalizeTitleKey] = titleKey;
        }
    }
}
