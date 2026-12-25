using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CollectionChannelsViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanViewCollectionChannels)]
[LimitPerMin]
public class CollectionChannelsController(
    EmployeeCenterDbContext context,
    LegacyCutoverPolicy cutoverPolicy,
    CurrencyService currencyService) : Controller
{
    private async Task<IActionResult?> RejectWhenReadOnlyAsync() =>
        await cutoverPolicy.AreWritesEnabledAsync(LegacyMigrationSourceKind.CollectionRecord)
            ? null
            : Conflict("Legacy collection channels are read-only after finance cutover.");

    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Finance",
        CascadedLinksIcon = "dollar-sign",
        CascadedLinksOrder = 5,
        LinkText = "Collection Channels",
        LinkOrder = 3)]
    public async Task<IActionResult> Index()
    {
        var channels = await context.CollectionChannels
            .Include(c => c.Payer)
            .Include(c => c.Payee)
            .Include(c => c.Contract)
            .OrderByDescending(c => c.CreateTime)
            .ToListAsync();

        return this.StackView(new IndexViewModel
        {
            Channels = channels
        });
    }

    [Authorize(Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> Create(int? contractId = null)
    {
        return this.StackView(new CreateViewModel
        {
            ContractId = contractId,
            AllCompanyEntities = await context.CompanyEntities.ToListAsync(),
            AllContracts = await context.Contracts.ToListAsync(),
            CurrencyOptions = await currencyService.GetOptionsAsync()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> Create(CreateViewModel model)
    {
        if (await RejectWhenReadOnlyAsync() is { } readOnly) return readOnly;
        if (ModelState.IsValid)
        {
            try
            {
                model.Currency = await currencyService.RequireActiveAsync(model.Currency);
                LegacyMoney.ToMinorUnits(model.ReferenceAmount, nameof(model.ReferenceAmount));
            }
            catch (InvalidOperationException exception) { ModelState.AddModelError(nameof(model.ReferenceAmount), exception.Message); }
        }
        if (ModelState.IsValid)
        {
            var channel = new CollectionChannel
            {
                PayerId = model.PayerId,
                PayeeId = model.PayeeId,
                ContractId = model.ContractId,
                ReferenceAmount = LegacyMoney.ToMinorUnits(model.ReferenceAmount, nameof(model.ReferenceAmount)),
                Currency = model.Currency,
                PaymentMethod = model.PaymentMethod,
                StartBillingDate = model.StartBillingDate,
                FirstPaymentDate = model.FirstPaymentDate,
                IsRecurring = model.IsRecurring,
                RecurringPeriod = model.RecurringPeriod,
                Status = CollectionChannelStatus.Active,
                CreateTime = DateTime.UtcNow
            };
            context.CollectionChannels.Add(channel);
            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        model.AllCompanyEntities = await context.CompanyEntities.ToListAsync();
        model.AllContracts = await context.Contracts.ToListAsync();
        model.CurrencyOptions = await currencyService.GetOptionsAsync(model.Currency);
        return this.StackView(model);
    }

    public async Task<IActionResult> Details(int id)
    {
        var channel = await context.CollectionChannels
            .Include(c => c.Payer)
            .Include(c => c.Payee)
            .Include(c => c.Contract)
            .Include(c => c.Records)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (channel == null)
        {
            return NotFound();
        }

        return this.StackView(new DetailsViewModel
        {
            Channel = channel,
            WritesEnabled = await cutoverPolicy.AreWritesEnabledAsync(LegacyMigrationSourceKind.CollectionRecord)
        });
    }

    [Authorize(Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> Edit(int id)
    {
        var channel = await context.CollectionChannels.FindAsync(id);
        if (channel == null)
        {
            return NotFound();
        }

        return this.StackView(new EditViewModel
        {
            Id = channel.Id,
            PayerId = channel.PayerId,
            PayeeId = channel.PayeeId,
            ContractId = channel.ContractId,
            ReferenceAmount = channel.ReferenceAmount / 100.0m,
            Currency = channel.Currency,
            PaymentMethod = channel.PaymentMethod,
            StartBillingDate = channel.StartBillingDate,
            FirstPaymentDate = channel.FirstPaymentDate,
            IsRecurring = channel.IsRecurring,
            RecurringPeriod = channel.RecurringPeriod,
            Status = channel.Status,
            AllCompanyEntities = await context.CompanyEntities.ToListAsync(),
            AllContracts = await context.Contracts.ToListAsync(),
            CurrencyOptions = await currencyService.GetOptionsAsync(channel.Currency)
        });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = AppPermissionNames.CanManageCollectionChannels)]
        public async Task<IActionResult> Edit(EditViewModel model)
        {
        if (await RejectWhenReadOnlyAsync() is { } readOnly) return readOnly;
        if (ModelState.IsValid)
        {
            var channel = await context.CollectionChannels.FindAsync(model.Id);
            if (channel == null)
            {
                return NotFound();
            }

            try { model.Currency = await currencyService.RequireActiveOrUnchangedAsync(model.Currency, channel.Currency); }
            catch (InvalidOperationException exception)
            {
                ModelState.AddModelError(nameof(model.Currency), exception.Message);
                model.AllCompanyEntities = await context.CompanyEntities.ToListAsync();
                model.AllContracts = await context.Contracts.ToListAsync();
                model.CurrencyOptions = await currencyService.GetOptionsAsync(channel.Currency);
                return this.StackView(model);
            }
            channel.PayerId = model.PayerId;
            channel.PayeeId = model.PayeeId;
            channel.ContractId = model.ContractId;
            try { channel.ReferenceAmount = LegacyMoney.ToMinorUnits(model.ReferenceAmount, nameof(model.ReferenceAmount)); }
            catch (InvalidOperationException exception)
            {
                ModelState.AddModelError(nameof(model.ReferenceAmount), exception.Message);
                model.AllCompanyEntities = await context.CompanyEntities.ToListAsync();
                model.AllContracts = await context.Contracts.ToListAsync();
                model.CurrencyOptions = await currencyService.GetOptionsAsync(channel.Currency);
                return this.StackView(model);
            }
            channel.Currency = model.Currency;
            channel.PaymentMethod = model.PaymentMethod;
            channel.StartBillingDate = model.StartBillingDate;
            channel.FirstPaymentDate = model.FirstPaymentDate;
            channel.IsRecurring = model.IsRecurring;
            channel.RecurringPeriod = model.RecurringPeriod;
            channel.Status = model.Status;

            await context.SaveChangesAsync();
            return RedirectToAction(nameof(Details), new { id = channel.Id });
        }

        model.AllCompanyEntities = await context.CompanyEntities.ToListAsync();
        model.AllContracts = await context.Contracts.ToListAsync();
        model.CurrencyOptions = await currencyService.GetOptionsAsync(model.Currency);
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> Terminate(int id)
    {
        if (await RejectWhenReadOnlyAsync() is { } readOnly) return readOnly;
        var channel = await context.CollectionChannels.FindAsync(id);
        if (channel == null)
        {
            return NotFound();
        }

        channel.Status = CollectionChannelStatus.Terminated;
        await context.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }
}
