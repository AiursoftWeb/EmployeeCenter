using Aiursoft.EmployeeCenter.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Views.Shared.Components.CurrencyMetadata;

public sealed class CurrencyMetadata(EmployeeCenterDbContext dbContext) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() => View(
        await dbContext.CurrencyDefinitions.AsNoTracking()
            .OrderBy(currency => currency.Code)
            .Select(currency => new CurrencyMetadataItem(currency.Code, currency.Symbol, currency.DecimalPlaces))
            .ToListAsync());
}

public sealed record CurrencyMetadataItem(string Code, string Symbol, int DecimalPlaces);
