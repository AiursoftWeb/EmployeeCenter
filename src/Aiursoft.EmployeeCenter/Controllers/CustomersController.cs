using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Models.CustomerViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class CustomersController : Controller
{
    [HttpGet]
    public IActionResult Index(string? keyword, int page = 1)
        => Redirect(Url.CompanyContactHub(role: "customer", keyword: keyword, page: page));

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public IActionResult Create()
    {
        TempData["CompanyEntityMessage"] = "Customers are now managed as company entities. Enable the Customer Company role below.";
        return RedirectToAction("Create", "CompanyEntity");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCompanyEntities)]
    public IActionResult Create(CustomerEditorViewModel model)
    {
        TempData["CompanyEntityMessage"] = "Independent customer creation is no longer available. Create a company entity and enable the Customer Company role.";
        return RedirectToAction("Create", "CompanyEntity");
    }
}
