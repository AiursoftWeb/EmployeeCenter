using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ProcurementViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanViewPayables)]
public class PayablesController(EmployeeCenterDbContext dbContext, IAuthorizationService authorizationService) : Controller
{
    [HttpGet]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Procurement Management", CascadedLinksIcon = "truck", CascadedLinksOrder = 4, LinkText = "Payables", LinkOrder = 4)]
    [FinancePageTitle("Payables")]
    public async Task<IActionResult> Index() => this.StackView(new PayableIndexViewModel
    {
        Payables = await dbContext.Payables.AsNoTracking().Include(item => item.Supplier).Include(item => item.BuyerCompanyEntity)
            .Include(item => item.DeliveryAcceptance)!.ThenInclude(item => item!.PurchaseOrder)
            .OrderBy(item => item.Status).ThenBy(item => item.DueDate).ToListAsync(),
        CanCreatePayments = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanCreatePayments)).Succeeded
    });
}
