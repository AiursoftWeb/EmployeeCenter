using System.Net.Sockets;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/servers")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ServersApiController(
    EmployeeCenterDbContext context,
    InfrastructureChangeLogService changeLog,
    UserManager<User> userManager) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> List([FromQuery] bool includeRetired = false)
    {
        var servers = await context.Servers
            .AsNoTracking()
            .Where(s => includeRetired || s.RetiredAt == null)
            .Include(s => s.Location)
            .Include(s => s.TechnicalOwner)
            .Include(s => s.Provider)
            .Include(s => s.CompanyEntity)
            .OrderBy(s => s.Hostname)
            .ThenBy(s => s.Id)
            .ToListAsync();

        var serviceCounts = await LoadAssociatedServiceCountsAsync();

        return this.Protocol(new ServerListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved servers.",
            Servers = servers.Select(s => MapServer(s, serviceCounts.GetValueOrDefault(s.Id))).ToList()
        });
    }

    [HttpGet("{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> Get(int id)
    {
        var server = await LoadServerAsync(id);
        if (server == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Server not found." });
        }

        var count = await CountAssociatedActiveServicesAsync(server.Id);
        return this.Protocol(new ServerDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved server details.",
            Server = MapServer(server, count)
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Create([FromBody] CreateServerRequest request)
    {
        var (normalizedHostname, normalizedIpv4, normalizedIpv6, error) = NormalizeIdentifiers(
            request.Hostname, request.ServerIp, request.Ipv6Address);
        if (error != null)
        {
            return this.InvalidInput(error);
        }

        if (normalizedHostname != null && await context.Servers.AnyAsync(s => s.NormalizedHostname == normalizedHostname))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A server with hostname '{normalizedHostname}' already exists."
            });
        }

        var refError = await ValidateReferencesAsync(
            request.LocationId, request.TechnicalOwnerId, request.ProviderId, request.CompanyEntityId);
        if (refError != null)
        {
            return this.InvalidInput(refError);
        }

        var detailLink = TrimOrNull(request.DetailLink);
        if (detailLink != null && !Uri.TryCreate(detailLink, UriKind.Absolute, out _))
        {
            return this.InvalidInput("DetailLink must be a valid absolute URL.");
        }

        var actorId = userManager.GetUserId(User);
        var createdId = 0;
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var now = DateTime.UtcNow;
            var server = new Server
            {
                Hostname = normalizedHostname,
                NormalizedHostname = normalizedHostname,
                ServerIp = normalizedIpv4,
                Ipv6Address = normalizedIpv6,
                DetailLink = detailLink,
                NotesMarkdown = TrimOrNull(request.NotesMarkdown),
                LocationId = request.LocationId,
                TechnicalOwnerId = TrimOrNull(request.TechnicalOwnerId),
                ProviderId = request.ProviderId,
                CompanyEntityId = request.CompanyEntityId,
                IsRegistryValidated = true,
                ConcurrencyToken = Guid.NewGuid().ToString(),
                CreatedAt = now,
                UpdatedAt = now
            };

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.Servers.Add(server);
            await context.SaveChangesAsync();
            changeLog.Add(nameof(Server), server.Id, "Created", null, InfrastructureChangeLogService.Snapshot(server), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            createdId = server.Id;
        });

        var reloaded = await LoadServerAsync(createdId);
        return this.Protocol(new ServerDetailResponse
        {
            Code = Code.JobDone,
            Message = "Server created.",
            Server = MapServer(reloaded!, 0)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateServerRequest request)
    {
        var server = await context.Servers.FirstOrDefaultAsync(s => s.Id == id);
        if (server == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Server not found." });
        }

        if (server.RetiredAt.HasValue)
        {
            return this.InvalidInput("Retired servers cannot be edited.");
        }

        if (!string.IsNullOrWhiteSpace(request.ConcurrencyToken) &&
            !string.Equals(request.ConcurrencyToken.Trim(), server.ConcurrencyToken, StringComparison.Ordinal))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Server was modified by another request. Refresh and retry with the latest ConcurrencyToken."
            });
        }

        var (normalizedHostname, normalizedIpv4, normalizedIpv6, error) = NormalizeIdentifiers(
            request.Hostname, request.ServerIp, request.Ipv6Address);
        if (error != null)
        {
            return this.InvalidInput(error);
        }

        if (normalizedHostname != null &&
            await context.Servers.AnyAsync(s => s.NormalizedHostname == normalizedHostname && s.Id != id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A server with hostname '{normalizedHostname}' already exists."
            });
        }

        var refError = await ValidateReferencesAsync(
            request.LocationId, request.TechnicalOwnerId, request.ProviderId, request.CompanyEntityId);
        if (refError != null)
        {
            return this.InvalidInput(refError);
        }

        var detailLink = TrimOrNull(request.DetailLink);
        if (detailLink != null && !Uri.TryCreate(detailLink, UriKind.Absolute, out _))
        {
            return this.InvalidInput("DetailLink must be a valid absolute URL.");
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.Servers.FirstAsync(s => s.Id == id);
            var before = InfrastructureChangeLogService.Snapshot(tracked);

            tracked.Hostname = normalizedHostname;
            tracked.NormalizedHostname = normalizedHostname;
            tracked.ServerIp = normalizedIpv4;
            tracked.Ipv6Address = normalizedIpv6;
            tracked.DetailLink = detailLink;
            tracked.NotesMarkdown = TrimOrNull(request.NotesMarkdown);
            tracked.LocationId = request.LocationId;
            tracked.TechnicalOwnerId = TrimOrNull(request.TechnicalOwnerId);
            tracked.ProviderId = request.ProviderId;
            tracked.CompanyEntityId = request.CompanyEntityId;
            tracked.IsRegistryValidated = true;
            tracked.ConcurrencyToken = Guid.NewGuid().ToString();
            tracked.UpdatedAt = DateTime.UtcNow;

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            changeLog.Add(nameof(Server), tracked.Id, "Updated", before, InfrastructureChangeLogService.Snapshot(tracked), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        var reloaded = await LoadServerAsync(id);
        var count = await CountAssociatedActiveServicesAsync(id);
        return this.Protocol(new ServerDetailResponse
        {
            Code = Code.JobDone,
            Message = "Server updated.",
            Server = MapServer(reloaded!, count)
        });
    }

    [HttpPost("{id:int}/retire")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Retire(int id, [FromBody] RetireResourceRequest? request)
    {
        var server = await context.Servers.FirstOrDefaultAsync(s => s.Id == id);
        if (server == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Server not found." });
        }

        if (server.RetiredAt.HasValue)
        {
            var alreadyRetired = await LoadServerAsync(id);
            return this.Protocol(new ServerDetailResponse
            {
                Code = Code.JobDone,
                Message = "Server is already retired.",
                Server = MapServer(alreadyRetired!, 0)
            });
        }

        if (!string.IsNullOrWhiteSpace(request?.ConcurrencyToken) &&
            !string.Equals(request.ConcurrencyToken.Trim(), server.ConcurrencyToken, StringComparison.Ordinal))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Server was modified by another request. Refresh and retry with the latest ConcurrencyToken."
            });
        }

        var activeRefs = await CountAssociatedActiveServicesAsync(id);
        if (activeRefs > 0)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Cannot retire server because {activeRefs} active service(s) still reference it."
            });
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.Servers.FirstAsync(s => s.Id == id);
            var before = InfrastructureChangeLogService.Snapshot(tracked);
            var now = DateTime.UtcNow;

            tracked.RetiredAt = now;
            tracked.RetiredByUserId = actorId;
            tracked.ConcurrencyToken = Guid.NewGuid().ToString();
            tracked.UpdatedAt = now;

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            changeLog.Add(nameof(Server), tracked.Id, "Retired", before, InfrastructureChangeLogService.Snapshot(tracked), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        var reloaded = await LoadServerAsync(id);
        return this.Protocol(new ServerDetailResponse
        {
            Code = Code.JobDone,
            Message = "Server retired.",
            Server = MapServer(reloaded!, 0)
        });
    }

    [HttpGet("providers")]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> ListProviders()
    {
        var providers = await context.Providers
            .AsNoTracking()
            .Include(p => p.Servers)
            .OrderBy(p => p.Name)
            .ToListAsync();

        return this.Protocol(new ProviderListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved server providers.",
            Providers = providers.Select(p => new ProviderDto
            {
                Id = p.Id,
                Name = p.Name,
                ServerCount = p.Servers.Count()
            }).ToList()
        });
    }

    [HttpPost("providers")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> CreateProvider([FromBody] CreateProviderRequest request)
    {
        string normalized;
        try
        {
            normalized = InfrastructureValueNormalizer.NormalizeName(request.Name);
        }
        catch (ArgumentException ex)
        {
            return this.InvalidInput(ex.Message);
        }

        if (await context.Providers.AnyAsync(p => p.NormalizedName == normalized))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Provider '{request.Name.Trim()}' already exists."
            });
        }

        var actorId = userManager.GetUserId(User);
        var providerName = request.Name.Trim();
        var createdId = 0;
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var provider = new Provider
            {
                Name = providerName,
                NormalizedName = normalized
            };

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.Providers.Add(provider);
            await context.SaveChangesAsync();
            changeLog.Add(nameof(Provider), provider.Id, "Created", null, new { provider.Name }, actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            createdId = provider.Id;
        });

        return this.Protocol(new ProviderResponse
        {
            Code = Code.JobDone,
            Message = "Provider created.",
            Provider = new ProviderDto
            {
                Id = createdId,
                Name = providerName,
                ServerCount = 0
            }
        });
    }

    [HttpDelete("providers/{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> DeleteProvider(int id)
    {
        var provider = await context.Providers.FirstOrDefaultAsync(p => p.Id == id);
        if (provider == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Provider not found." });
        }

        var serverCount = await context.Servers.CountAsync(s => s.ProviderId == id);
        if (serverCount > 0)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Cannot delete provider '{provider.Name}' because {serverCount} server(s) reference it."
            });
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.Providers.FirstAsync(p => p.Id == id);
            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.Providers.Remove(tracked);
            changeLog.Add(nameof(Provider), tracked.Id, "Deleted", new { tracked.Name }, null, actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "Provider deleted."
        });
    }

    private static (string? Hostname, string? Ipv4, string? Ipv6, string? Error) NormalizeIdentifiers(
        string? hostname, string? serverIp, string? ipv6Address)
    {
        string? normalizedHostname;
        string? normalizedIpv4;
        string? normalizedIpv6;
        try
        {
            normalizedHostname = InfrastructureValueNormalizer.NormalizeOptionalHostname(hostname);
            if (normalizedHostname != null && normalizedHostname.Length > 100)
            {
                return (null, null, null, "Normalized hostname cannot exceed 100 characters.");
            }

            normalizedIpv4 = InfrastructureValueNormalizer.NormalizeOptionalIp(serverIp, AddressFamily.InterNetwork);
            normalizedIpv6 = InfrastructureValueNormalizer.NormalizeOptionalIp(ipv6Address, AddressFamily.InterNetworkV6);
        }
        catch (ArgumentException ex)
        {
            return (null, null, null, ex.Message);
        }

        if (normalizedHostname == null && normalizedIpv4 == null && normalizedIpv6 == null)
        {
            return (null, null, null, "At least one of Hostname, ServerIp (IPv4), or Ipv6Address must be provided.");
        }

        return (normalizedHostname, normalizedIpv4, normalizedIpv6, null);
    }

    private async Task<string?> ValidateReferencesAsync(
        int? locationId, string? technicalOwnerId, int? providerId, int? companyEntityId)
    {
        if (locationId.HasValue && !await context.Locations.AnyAsync(l => l.Id == locationId.Value))
        {
            return $"Location '{locationId.Value}' does not exist.";
        }

        if (!string.IsNullOrWhiteSpace(technicalOwnerId) &&
            !await context.Users.AnyAsync(u => u.Id == technicalOwnerId.Trim()))
        {
            return $"TechnicalOwner '{technicalOwnerId}' does not exist.";
        }

        if (providerId.HasValue && !await context.Providers.AnyAsync(p => p.Id == providerId.Value))
        {
            return $"Provider '{providerId.Value}' does not exist.";
        }

        if (companyEntityId.HasValue && !await context.CompanyEntities.AnyAsync(c => c.Id == companyEntityId.Value))
        {
            return $"Company entity '{companyEntityId.Value}' does not exist.";
        }

        return null;
    }

    private Task<Server?> LoadServerAsync(int id) =>
        context.Servers
            .AsNoTracking()
            .Include(s => s.Location)
            .Include(s => s.TechnicalOwner)
            .Include(s => s.Provider)
            .Include(s => s.CompanyEntity)
            .FirstOrDefaultAsync(s => s.Id == id);

    private async Task<Dictionary<int, int>> LoadAssociatedServiceCountsAsync()
    {
        var activeServices = await context.Services
            .AsNoTracking()
            .Where(s => s.RetiredAt == null)
            .Select(s => new { s.ServerId, s.FrpsServerId })
            .ToListAsync();

        var counts = new Dictionary<int, int>();
        foreach (var svc in activeServices)
        {
            if (svc.ServerId.HasValue)
            {
                counts[svc.ServerId.Value] = counts.GetValueOrDefault(svc.ServerId.Value) + 1;
            }

            if (svc.FrpsServerId.HasValue && svc.FrpsServerId != svc.ServerId)
            {
                counts[svc.FrpsServerId.Value] = counts.GetValueOrDefault(svc.FrpsServerId.Value) + 1;
            }
        }

        return counts;
    }

    private Task<int> CountAssociatedActiveServicesAsync(int serverId) =>
        context.Services.CountAsync(s => s.RetiredAt == null && (s.ServerId == serverId || s.FrpsServerId == serverId));

    private static ServerDto MapServer(Server server, int associatedServiceCount) => new()
    {
        Id = server.Id,
        Hostname = server.Hostname,
        ServerIp = server.ServerIp,
        Ipv6Address = server.Ipv6Address,
        DetailLink = server.DetailLink,
        NotesMarkdown = server.NotesMarkdown,
        LocationId = server.LocationId,
        LocationName = server.Location?.Name,
        TechnicalOwnerId = server.TechnicalOwnerId,
        TechnicalOwnerDisplayName = server.TechnicalOwner?.DisplayName,
        ProviderId = server.ProviderId,
        ProviderName = server.Provider?.Name,
        CompanyEntityId = server.CompanyEntityId,
        CompanyEntityName = server.CompanyEntity?.CompanyName,
        IsRegistryValidated = server.IsRegistryValidated,
        ConcurrencyToken = server.ConcurrencyToken,
        RetiredAt = server.RetiredAt,
        RetiredByUserId = server.RetiredByUserId,
        AssociatedServiceCount = associatedServiceCount,
        CreatedAt = server.CreatedAt,
        UpdatedAt = server.UpdatedAt
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
