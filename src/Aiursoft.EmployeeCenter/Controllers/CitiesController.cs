using Aiursoft.EmployeeCenter.Services.Expenses;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Controllers;

[ApiController]
[Authorize]
[Route("api/cities")]
public sealed class CitiesController(CityCatalogService cityCatalogService) : ControllerBase
{
    [HttpGet("search")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Search(
        [FromQuery] string? q,
        [FromQuery] int limit = CityCatalogService.DefaultLimit)
    {
        if (limit is < 1 or > CityCatalogService.MaximumLimit)
            return BadRequest($"Limit must be between 1 and {CityCatalogService.MaximumLimit}.");
        return Ok(cityCatalogService.Search(q, limit).Select(city => new
        {
            code = city.Code,
            name = city.Name,
            province = city.Province,
            label = city.Label
        }));
    }
}
