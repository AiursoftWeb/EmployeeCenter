using Aiursoft.EmployeeCenter.Services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Views.Shared.Components.PayablePaymentContinuation;

public class PayablePaymentContinuation(IAuthorizationService authorization, PayablePaymentEntryService entries) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(Guid orderId)
    {
        if (!(await authorization.AuthorizeAsync(UserClaimsPrincipal, "CanCreatePayments")).Succeeded ||
            !(await authorization.AuthorizeAsync(UserClaimsPrincipal, "CanViewPayables")).Succeeded)
            return Content(string.Empty);
        return View(await entries.GetAsync(orderId));
    }
}
