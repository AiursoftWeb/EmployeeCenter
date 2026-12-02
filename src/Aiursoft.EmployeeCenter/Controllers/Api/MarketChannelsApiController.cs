using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/market-channels")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class MarketChannelsApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? managerId = null,
        [FromQuery] string? search = null)
    {
        var query = context.MarketChannels
            .AsNoTracking()
            .Include(m => m.Manager)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(managerId))
        {
            var trimmedManagerId = managerId.Trim();
            query = query.Where(m => m.ManagerId == trimmedManagerId);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(m =>
                m.Name.Contains(term) ||
                m.TargetAudience.Contains(term) ||
                (m.Description != null && m.Description.Contains(term)));
        }

        var items = await query
            .OrderByDescending(m => m.CreationTime)
            .ToListAsync();

        return this.Protocol(new MarketChannelListResponse
        {
            Code = Code.ResultShown,
            Message = "Market channels retrieved.",
            MarketChannels = items.Select(MapChannel).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var item = await context.MarketChannels
            .AsNoTracking()
            .Include(m => m.Manager)
            .FirstOrDefaultAsync(m => m.Id == id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Market channel #{id} not found." });
        }

        return this.Protocol(new MarketChannelDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Market channel retrieved.",
            MarketChannel = MapChannel(item)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageMarketChannels)]
    public async Task<IActionResult> Create([FromBody] SaveMarketChannelRequest request)
    {
        var manager = await userManager.FindByIdAsync(request.ManagerId.Trim());
        if (manager == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Manager user '{request.ManagerId}' not found."
            });
        }

        var item = new MarketChannel
        {
            Name = request.Name.Trim(),
            ManagerId = manager.Id,
            TargetAudience = request.TargetAudience.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            CreationTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow
        };

        context.MarketChannels.Add(item);
        await context.SaveChangesAsync();

        var loaded = await context.MarketChannels
            .AsNoTracking()
            .Include(m => m.Manager)
            .FirstAsync(m => m.Id == item.Id);

        return this.Protocol(new MarketChannelDetailResponse
        {
            Code = Code.JobDone,
            Message = "Market channel created.",
            MarketChannel = MapChannel(loaded)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageMarketChannels)]
    public async Task<IActionResult> Update(int id, [FromBody] SaveMarketChannelRequest request)
    {
        var item = await context.MarketChannels.FindAsync(id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Market channel #{id} not found." });
        }

        var manager = await userManager.FindByIdAsync(request.ManagerId.Trim());
        if (manager == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Manager user '{request.ManagerId}' not found."
            });
        }

        item.Name = request.Name.Trim();
        item.ManagerId = manager.Id;
        item.TargetAudience = request.TargetAudience.Trim();
        item.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        item.UpdateTime = DateTime.UtcNow;

        await context.SaveChangesAsync();

        var loaded = await context.MarketChannels
            .AsNoTracking()
            .Include(m => m.Manager)
            .FirstAsync(m => m.Id == item.Id);

        return this.Protocol(new MarketChannelDetailResponse
        {
            Code = Code.JobDone,
            Message = "Market channel updated.",
            MarketChannel = MapChannel(loaded)
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageMarketChannels)]
    public async Task<IActionResult> Delete(int id)
    {
        var item = await context.MarketChannels.FindAsync(id);
        if (item == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Market channel #{id} not found." });
        }

        context.MarketChannels.Remove(item);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Market channel deleted." });
    }

    private static MarketChannelDto MapChannel(MarketChannel item) => new()
    {
        Id = item.Id,
        Name = item.Name,
        ManagerId = item.ManagerId,
        ManagerDisplayName = item.Manager?.DisplayName,
        TargetAudience = item.TargetAudience,
        Description = item.Description,
        CreationTime = item.CreationTime,
        UpdateTime = item.UpdateTime
    };
}
