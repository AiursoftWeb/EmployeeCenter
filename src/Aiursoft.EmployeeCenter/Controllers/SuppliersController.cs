using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ProcurementViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanManageSuppliers)]
public class SuppliersController(EmployeeCenterDbContext dbContext, UserManager<User> userManager,
    ProcurementService procurementService, IStringLocalizer<FinanceUiResource> financeLocalizer,
    ILogger<SuppliersController> logger) : Controller
{
    [HttpGet]
    [RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Procurement Management", CascadedLinksIcon = "truck", CascadedLinksOrder = 4, LinkText = "Suppliers", LinkOrder = 1)]
    [FinancePageTitle("Suppliers")]
    public async Task<IActionResult> Index() => this.StackView(new SupplierIndexViewModel
    {
        Suppliers = await dbContext.Suppliers.AsNoTracking().OrderBy(item => item.Code).ToListAsync()
    });

    [HttpGet]
    public async Task<IActionResult> EditBank(int id)
    {
        var supplier = await dbContext.Suppliers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
        if (supplier == null) return NotFound();
        return this.StackView(new SupplierBankEditorViewModel
        {
            SupplierId = supplier.Id, Version = supplier.Version, SupplierName = supplier.LegalName,
            BankName = supplier.BankName ?? string.Empty,
            BankAccountName = supplier.BankAccountName ?? string.Empty,
            BankAccount = string.Empty
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditBank(SupplierBankEditorViewModel model)
    {
        if (!ModelState.IsValid) return BadRequest("Bank name, recipient name, bank account and change reason are required.");
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Unauthorized();
        try
        {
            await procurementService.UpdateSupplierBankDetailsAsync(model.SupplierId, model.Version,
                model.BankName, model.BankAccountName, model.BankAccount, model.Reason, actor);
            TempData["SupplierBankNotice"] = "Supplier bank details updated with an audit record. Finance must independently verify them before payment.";
            return RedirectToAction(nameof(Index));
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("Supplier information changed; reload before editing bank details."); }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
    }

    [HttpGet]
    public IActionResult Create() => RedirectToAction(nameof(Index));

    [HttpPost, ValidateAntiForgeryToken]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    [FinancePageTitle("Suppliers")]
    public async Task<IActionResult> Create(SupplierEditorViewModel model)
    {
        if (!ModelState.IsValid)
        {
            ModelState.AddModelError(string.Empty, financeLocalizer["Enter valid supplier information."]);
            return await CreateErrorAsync(model);
        }
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await procurementService.CreateSupplierAsync(model.Code, model.LegalName, model.ShortName, model.TaxIdentifier,
                model.ContactName, model.ContactInfo, model.BankName, model.BankAccount, model.BankAccountName, user);
            TempData["SupplierCreated"] = true;
            return RedirectToAction(nameof(Index));
        }
        catch (SupplierCodeConflictException)
        {
            ModelState.AddModelError(nameof(model.Code), financeLocalizer["A supplier with this code already exists. Use the existing supplier or enter a different code."]);
        }
        catch (InvalidOperationException)
        {
            ModelState.AddModelError(string.Empty, financeLocalizer["Enter valid supplier information."]);
        }
        catch (DbUpdateException exception)
        {
            logger.LogError(exception, "Failed to create a supplier.");
            ModelState.AddModelError(string.Empty, financeLocalizer["The supplier could not be saved. Try again. If the problem persists, contact an administrator."]);
        }
        return await CreateErrorAsync(model);
    }

    private async Task<IActionResult> CreateErrorAsync(SupplierEditorViewModel model) =>
        this.StackView(new SupplierIndexViewModel
        {
            Suppliers = await dbContext.Suppliers.AsNoTracking().OrderBy(item => item.Code).ToListAsync(),
            Editor = model
        }, nameof(Index));
}
