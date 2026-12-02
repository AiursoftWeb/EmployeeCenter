using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/customers")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class CustomersApiController(EmployeeCenterDbContext context) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? companyEntityId = null,
        [FromQuery] string? search = null)
    {
        var query = context.CustomerRelationships
            .AsNoTracking()
            .Include(c => c.CompanyEntity)
            .AsQueryable();

        if (companyEntityId.HasValue)
        {
            query = query.Where(c => c.CompanyEntityId == companyEntityId.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(c =>
                c.Name.Contains(term) ||
                (c.Email != null && c.Email.Contains(term)) ||
                (c.Phone != null && c.Phone.Contains(term)) ||
                (c.JobTitle != null && c.JobTitle.Contains(term)) ||
                (c.WeChatId != null && c.WeChatId.Contains(term)));
        }

        var items = await query
            .OrderByDescending(c => c.CreationTime)
            .ToListAsync();

        return this.Protocol(new CustomerListResponse
        {
            Code = Code.ResultShown,
            Message = "Customers retrieved.",
            Customers = items.Select(MapCustomer).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var item = await context.CustomerRelationships
            .AsNoTracking()
            .Include(c => c.CompanyEntity)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Customer #{id} not found." });
        }

        return this.Protocol(new CustomerDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Customer retrieved.",
            Customer = MapCustomer(item)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Create([FromBody] SaveCustomerRequest request)
    {
        if (request.CompanyEntityId.HasValue &&
            !await context.CompanyEntities.AnyAsync(e => e.Id == request.CompanyEntityId.Value))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Company entity #{request.CompanyEntityId.Value} not found."
            });
        }

        var item = new CustomerRelationship
        {
            CompanyEntityId = request.CompanyEntityId,
            Name = request.Name.Trim(),
            JobTitle = NormalizeOptional(request.JobTitle),
            Email = NormalizeOptional(request.Email),
            Phone = NormalizeOptional(request.Phone),
            Address = NormalizeOptional(request.Address),
            WeChatId = NormalizeOptional(request.WeChatId),
            Remark = NormalizeOptional(request.Remark),
            CreationTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow
        };

        context.CustomerRelationships.Add(item);
        await context.SaveChangesAsync();

        var loaded = await context.CustomerRelationships
            .AsNoTracking()
            .Include(c => c.CompanyEntity)
            .FirstAsync(c => c.Id == item.Id);

        return this.Protocol(new CustomerDetailResponse
        {
            Code = Code.JobDone,
            Message = "Customer created.",
            Customer = MapCustomer(loaded)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Update(int id, [FromBody] SaveCustomerRequest request)
    {
        var item = await context.CustomerRelationships.FindAsync(id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Customer #{id} not found." });
        }

        if (request.CompanyEntityId.HasValue &&
            !await context.CompanyEntities.AnyAsync(e => e.Id == request.CompanyEntityId.Value))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Company entity #{request.CompanyEntityId.Value} not found."
            });
        }

        item.CompanyEntityId = request.CompanyEntityId;
        item.Name = request.Name.Trim();
        item.JobTitle = NormalizeOptional(request.JobTitle);
        item.Email = NormalizeOptional(request.Email);
        item.Phone = NormalizeOptional(request.Phone);
        item.Address = NormalizeOptional(request.Address);
        item.WeChatId = NormalizeOptional(request.WeChatId);
        item.Remark = NormalizeOptional(request.Remark);
        item.UpdateTime = DateTime.UtcNow;

        await context.SaveChangesAsync();

        var loaded = await context.CustomerRelationships
            .AsNoTracking()
            .Include(c => c.CompanyEntity)
            .FirstAsync(c => c.Id == item.Id);

        return this.Protocol(new CustomerDetailResponse
        {
            Code = Code.JobDone,
            Message = "Customer updated.",
            Customer = MapCustomer(loaded)
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Delete(int id)
    {
        var item = await context.CustomerRelationships.FindAsync(id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Customer #{id} not found." });
        }

        context.CustomerRelationships.Remove(item);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Customer deleted." });
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static CustomerDto MapCustomer(CustomerRelationship item) => new()
    {
        Id = item.Id,
        CompanyEntityId = item.CompanyEntityId,
        CompanyEntityName = item.CompanyEntity?.CompanyName,
        Name = item.Name,
        JobTitle = item.JobTitle,
        Email = item.Email,
        Phone = item.Phone,
        Address = item.Address,
        WeChatId = item.WeChatId,
        Remark = item.Remark,
        CreationTime = item.CreationTime,
        UpdateTime = item.UpdateTime
    };
}
