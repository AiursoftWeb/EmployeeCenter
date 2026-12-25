using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ExpenseClaimViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanApproveReimbursement)]
public class ExpenseRulesController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    ExpenseRuleManagementService service,
    CurrencyService currencyService) : Controller
{
    [HttpGet]
    [RenderInNavBar(NavGroupName = "Career", NavGroupOrder = 1, CascadedLinksGroupName = "Expense Claims", CascadedLinksIcon = "receipt", CascadedLinksOrder = 6, LinkText = "Expense Rules", LinkOrder = 4)]
    [FinancePageTitle("Expense Rule Management")]
    public async Task<IActionResult> Index() => this.StackView(new ExpenseRuleManagementViewModel
    {
        Companies = await dbContext.CompanyEntities.AsNoTracking().OrderBy(value => value.CompanyName).ToListAsync(),
        Standards = await dbContext.ExpenseStandards.AsNoTracking().Include(value => value.CompanyEntity).OrderByDescending(value => value.EffectiveFrom).ToListAsync(),
        Definitions = await dbContext.ExpenseDetailDefinitions.AsNoTracking().Include(value => value.CompanyEntity).OrderBy(value => value.Key).ToListAsync(),
        CurrencyOptions = await currencyService.GetOptionsAsync(),
        SupportedCategories = ExpenseCategoryCodes.SupportedNewCategories
    });

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateStandard(CreateExpenseStandardViewModel model)
    {
        if (!ModelState.IsValid) return BadRequest("Enter a valid expense standard.");
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await service.CreateStandardAsync(model.CompanyEntityId, model.CategoryCode, model.Currency, model.LimitBasis, model.LimitAmount, model.Severity, model.EffectiveFrom, model.EffectiveTo, user);
            return RedirectToAction(nameof(Index));
        }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
        catch (DbUpdateException) { return Conflict("The expense standard changed concurrently."); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateStandard(long id, long version)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { await service.DeactivateStandardAsync(id, version, user); return RedirectToAction(nameof(Index)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The expense standard changed concurrently."); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateDefinition(CreateExpenseDefinitionViewModel model)
    {
        if (!ModelState.IsValid) return BadRequest("Enter a valid expense field definition.");
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try
        {
            await service.CreateDefinitionAsync(model.CompanyEntityId, ExpenseCategoryCodes.ProjectPurchase, model.Key, model.DisplayName, model.DataType, model.IsRequired, model.MaxLength, model.EffectiveFrom, user);
            return RedirectToAction(nameof(Index));
        }
        catch (InvalidOperationException exception) { return BadRequest(exception.Message); }
        catch (DbUpdateException) { return Conflict("The expense definition changed concurrently."); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateDefinition(long id, long version)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { await service.DeactivateDefinitionAsync(id, version, DateTime.UtcNow.Date, user); return RedirectToAction(nameof(Index)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The expense definition changed concurrently."); }
    }
}
