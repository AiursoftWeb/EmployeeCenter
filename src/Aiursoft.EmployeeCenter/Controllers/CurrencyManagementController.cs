using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.UiStack.Navigation;
using Aiursoft.EmployeeCenter.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class CurrencyManagementController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    CurrencyManagementService managementService) : Controller
{
    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Finance",
        CascadedLinksIcon = "shopping-cart",
        CascadedLinksOrder = 4,
        LinkText = "Currencies & Exchange Rates",
        LinkOrder = 2)]
    [FinancePageTitle("Currency & Exchange Rate Management")]
    public async Task<IActionResult> Index()
    {
        var canManage = (await authorizationService.AuthorizeAsync(
            User, AppPermissionNames.CanManageCurrenciesAndExchangeRates)).Succeeded;
        return this.StackView(new CurrencyManagementViewModel
        {
            Currencies = await dbContext.CurrencyDefinitions.AsNoTracking()
                .OrderByDescending(currency => currency.IsActive)
                .ThenBy(currency => currency.DisplayOrder)
                .ThenBy(currency => currency.Code)
                .ToListAsync(),
            ExchangeRates = await dbContext.ExchangeRateDefinitions.AsNoTracking()
                .Include(rate => rate.FromCurrency)
                .Include(rate => rate.ToCurrency)
                .OrderByDescending(rate => rate.IsActive)
                .ThenByDescending(rate => rate.EffectiveFrom)
                .ThenBy(rate => rate.FromCurrencyCode)
                .ThenBy(rate => rate.ToCurrencyCode)
                .ToListAsync(),
            CanManage = canManage
        });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageCurrenciesAndExchangeRates)]
    public async Task<IActionResult> CreateCurrency(CreateCurrencyViewModel model)
    {
        if (!ModelState.IsValid) return Error("Enter valid currency information.");
        var actor = await userManager.GetUserAsync(User); if (actor == null) return Unauthorized();
        try
        {
            await managementService.CreateCurrencyAsync(model.Code, model.Name, model.Symbol,
                model.DecimalPlaces, model.DisplayOrder, actor);
            return RedirectToAction(nameof(Index));
        }
        catch (InvalidOperationException exception) { return Error(exception.Message); }
        catch (DbUpdateException) { return Conflict("The currency already exists or changed concurrently."); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageCurrenciesAndExchangeRates)]
    public async Task<IActionResult> EditCurrency(EditCurrencyViewModel model)
    {
        if (!ModelState.IsValid) return Error("Enter valid currency information.");
        var actor = await userManager.GetUserAsync(User); if (actor == null) return Unauthorized();
        try
        {
            await managementService.UpdateCurrencyAsync(model.Code, model.Version, model.Name, model.Symbol,
                model.DecimalPlaces, model.DisplayOrder, actor);
            return RedirectToAction(nameof(Index));
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The currency changed concurrently. Reload and try again."); }
        catch (InvalidOperationException exception) { return Error(exception.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageCurrenciesAndExchangeRates)]
    public async Task<IActionResult> DeactivateCurrency(CurrencyStateViewModel model) =>
        await ChangeCurrencyState(model, false);

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageCurrenciesAndExchangeRates)]
    public async Task<IActionResult> ReactivateCurrency(CurrencyStateViewModel model) =>
        await ChangeCurrencyState(model, true);

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageCurrenciesAndExchangeRates)]
    public async Task<IActionResult> CreateRate(CreateExchangeRateViewModel model)
    {
        if (!ModelState.IsValid) return Error("Enter valid exchange-rate information.");
        var actor = await userManager.GetUserAsync(User); if (actor == null) return Unauthorized();
        try
        {
            await managementService.CreateRateAsync(model.FromCurrencyCode, model.ToCurrencyCode,
                model.Rate, model.EffectiveFrom, model.Source, model.Note, actor);
            return RedirectToAction(nameof(Index));
        }
        catch (InvalidOperationException exception) { return Error(exception.Message); }
        catch (DbUpdateException) { return Conflict("That currency pair and effective date already exist."); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageCurrenciesAndExchangeRates)]
    public async Task<IActionResult> DeactivateRate(ExchangeRateStateViewModel model)
    {
        var actor = await userManager.GetUserAsync(User); if (actor == null) return Unauthorized();
        try
        {
            await managementService.DeactivateRateAsync(model.Id, model.Version, actor);
            return RedirectToAction(nameof(Index));
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The exchange rate changed concurrently. Reload and try again."); }
    }

    private async Task<IActionResult> ChangeCurrencyState(CurrencyStateViewModel model, bool isActive)
    {
        if (!ModelState.IsValid) return Error("Enter a valid currency.");
        var actor = await userManager.GetUserAsync(User); if (actor == null) return Unauthorized();
        try
        {
            if (isActive)
                await managementService.ReactivateCurrencyAsync(model.Code, model.Version, actor);
            else
                await managementService.DeactivateCurrencyAsync(model.Code, model.Version, actor);
            return RedirectToAction(nameof(Index));
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The currency changed concurrently. Reload and try again."); }
        catch (InvalidOperationException exception) { return Error(exception.Message); }
    }

    private IActionResult Error(string message)
    {
        TempData["CurrencyManagementError"] = message;
        return RedirectToAction(nameof(Index));
    }
}
