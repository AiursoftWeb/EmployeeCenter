using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.DnsAudit;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/services")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ServicesApiController(
    EmployeeCenterDbContext context,
    DnsAuditSnapshotCache dnsAuditSnapshotCache,
    ServiceAuditStore serviceAuditStore,
    IAuthorizationService authorizationService,
    InfrastructureChangeLogService changeLog,
    InfrastructureDataQualityService dataQualityService,
    UserManager<User> userManager) : ControllerBase
{
    [HttpGet("summary")]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> Summary([FromQuery] int? serverId = null)
    {
        if (serverId.HasValue && !await context.Servers.AnyAsync(s => s.Id == serverId.Value))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Server '{serverId.Value}' not found." });
        }

        var query = context.Services
            .AsNoTracking()
            .Where(s => s.RetiredAt == null)
            .Include(s => s.Server)
                .ThenInclude(srv => srv!.Location)
            .Include(s => s.DnsProvider)
            .AsQueryable();

        if (serverId.HasValue)
        {
            query = query.Where(s => s.ServerId == serverId.Value || s.FrpsServerId == serverId.Value);
        }

        var services = await query.ToListAsync();
        var activeServerIds = services.Select(s => s.ServerId).Where(id => id.HasValue).Distinct().Count();
        var activeLocationIds = services.Select(s => s.Server?.LocationId).Where(id => id.HasValue).Distinct().Count();

        var response = new ServiceSummaryResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved infrastructure service summary.",
            TotalServices = services.Count,
            RunningServices = services.Count(s => s.Status == ServiceStatus.Running),
            AssignedServices = services.Count(s => s.ServerId.HasValue),
            CloudflareProxiedServices = services.Count(s => s.IsCloudflareProxied),
            FrpsServices = services.Count(s => s.IsViaFrps),
            AuthentikIntegratedServices = services.Count(s => s.AuthentikIntegrated),
            SelfDevelopedServices = services.Count(s => s.IsSelfDeveloped),
            ActiveServerCount = activeServerIds,
            ActiveLocationCount = activeLocationIds,
            ServerDistribution = services
                .GroupBy(s => s.Server?.Hostname ?? "Unassigned", StringComparer.OrdinalIgnoreCase)
                .Select(g => new InfrastructureCountBucketDto { Label = g.Key, Count = g.Count() })
                .OrderByDescending(b => b.Count)
                .ThenBy(b => b.Label, StringComparer.Ordinal)
                .ToList(),
            LocationDistribution = services
                .GroupBy(s => s.Server?.Location?.Name ?? "Unassigned", StringComparer.OrdinalIgnoreCase)
                .Select(g => new InfrastructureCountBucketDto { Label = g.Key, Count = g.Count() })
                .OrderByDescending(b => b.Count)
                .ThenBy(b => b.Label, StringComparer.Ordinal)
                .ToList(),
            DnsProviderDistribution = services
                .GroupBy(s => s.DnsProvider?.Name ?? "Unassigned", StringComparer.OrdinalIgnoreCase)
                .Select(g => new InfrastructureCountBucketDto { Label = g.Key, Count = g.Count() })
                .OrderByDescending(b => b.Count)
                .ThenBy(b => b.Label, StringComparer.Ordinal)
                .ToList(),
            StatusDistribution = services
                .GroupBy(s => s.Status.ToString(), StringComparer.Ordinal)
                .Select(g => new InfrastructureCountBucketDto { Label = g.Key, Count = g.Count() })
                .OrderByDescending(b => b.Count)
                .ThenBy(b => b.Label, StringComparer.Ordinal)
                .ToList(),
            PurposeDistribution = services
                .GroupBy(s => s.Purpose.ToString(), StringComparer.Ordinal)
                .Select(g => new InfrastructureCountBucketDto { Label = g.Key, Count = g.Count() })
                .OrderByDescending(b => b.Count)
                .ThenBy(b => b.Label, StringComparer.Ordinal)
                .ToList()
        };

        var canViewAudit = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewServiceAudit)).Succeeded;
        if (canViewAudit)
        {
            var snapshot = await serviceAuditStore.LoadSnapshotAsync(dnsAuditSnapshotCache.Current);
            if (snapshot.Report != null)
            {
                var health = DnsAuditHealthCalculator.Calculate(services.Select(s => s.Id).ToList(), snapshot.Report);
                response.OperationalPercentage = health.Percentage;
                response.DnsAuditCriticalCount = snapshot.Report.CriticalCount;
                response.DnsAuditErrorCount = snapshot.Report.ErrorCount;
                response.DnsAuditWarningCount = snapshot.Report.WarningCount;
                response.DnsAuditGeneratedAt = snapshot.Report.GeneratedAt;
            }
        }

        return this.Protocol(response);
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> List(
        [FromQuery] int? serverId = null,
        [FromQuery] bool includeRetired = false,
        [FromQuery] string? status = null,
        [FromQuery] string? purpose = null,
        [FromQuery] string? search = null)
    {
        if (serverId.HasValue && !await context.Servers.AnyAsync(s => s.Id == serverId.Value))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Server '{serverId.Value}' not found." });
        }

        var query = context.Services
            .AsNoTracking()
            .Where(s => includeRetired || s.RetiredAt == null)
            .Include(s => s.CompanyEntity)
            .Include(s => s.AlternativeService)
            .Include(s => s.Server)
            .Include(s => s.FrpsServer)
            .Include(s => s.DnsProvider)
            .AsQueryable();

        if (serverId.HasValue)
        {
            query = query.Where(s => s.ServerId == serverId.Value || s.FrpsServerId == serverId.Value);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ServiceStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
            {
                return this.InvalidInput($"Invalid service status '{status}'. Allowed: {string.Join(", ", Enum.GetNames<ServiceStatus>())}.");
            }

            query = query.Where(s => s.Status == parsedStatus);
        }

        if (!string.IsNullOrWhiteSpace(purpose))
        {
            if (!Enum.TryParse<ServicePurpose>(purpose.Trim(), ignoreCase: true, out var parsedPurpose))
            {
                return this.InvalidInput($"Invalid service purpose '{purpose}'. Allowed: {string.Join(", ", Enum.GetNames<ServicePurpose>())}.");
            }

            query = query.Where(s => s.Purpose == parsedPurpose);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(s =>
                s.PrimaryDomain.Contains(term) ||
                (s.Name != null && s.Name.Contains(term)) ||
                (s.Remark != null && s.Remark.Contains(term)));
        }

        var services = await query
            .OrderBy(s => s.PrimaryDomain)
            .ToListAsync();

        var observations = await LoadObservationsIfAuthorizedAsync();

        return this.Protocol(new ServiceListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved services.",
            Services = services.Select(s => MapService(s, observations.GetValueOrDefault(s.Id))).ToList()
        });
    }

    [HttpGet("{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> Get(int id)
    {
        var service = await LoadServiceAsync(id);
        if (service == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Service not found." });
        }

        var observations = await LoadObservationsIfAuthorizedAsync();
        return this.Protocol(new ServiceDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved service details.",
            Service = MapService(service, observations.GetValueOrDefault(service.Id))
        });
    }

    [HttpGet("data-quality")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> DataQuality()
    {
        var issues = await dataQualityService.ScanAsync(HttpContext.RequestAborted);
        return this.Protocol(new InfrastructureDataQualityResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully completed infrastructure data quality scan.",
            Issues = issues.Select(i => new InfrastructureDataQualityIssueDto
            {
                Severity = i.Severity,
                ResourceType = i.ResourceType,
                ResourceId = i.ResourceId,
                Code = i.Code,
                Message = i.Details
            }).ToList()
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Create([FromBody] CreateServiceRequest request)
    {
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return this.InvalidInput("Service name is required.");
        }

        string normalizedDomain;
        try
        {
            normalizedDomain = InfrastructureValueNormalizer.NormalizeDomain(request.PrimaryDomain);
        }
        catch (ArgumentException ex)
        {
            return this.InvalidInput(ex.Message);
        }

        if (!Enum.TryParse<ServiceStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            return this.InvalidInput($"Invalid service status '{request.Status}'. Allowed: {string.Join(", ", Enum.GetNames<ServiceStatus>())}.");
        }

        if (!Enum.TryParse<ServicePurpose>(request.Purpose.Trim(), ignoreCase: true, out var purpose))
        {
            return this.InvalidInput($"Invalid service purpose '{request.Purpose}'. Allowed: {string.Join(", ", Enum.GetNames<ServicePurpose>())}.");
        }

        if (await context.Services.AnyAsync(s => s.NormalizedPrimaryDomain == normalizedDomain))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A service with primary domain '{normalizedDomain}' already exists."
            });
        }

        var frpsServerId = request.IsViaFrps ? request.FrpsServerId : null;
        var validationError = await ValidateServiceRelationsAsync(
            serviceId: null,
            request.CompanyEntityId,
            request.AlternativeServiceId,
            request.ServerId,
            request.IsViaFrps,
            frpsServerId,
            request.DnsProviderId);
        if (validationError != null)
        {
            return this.InvalidInput(validationError);
        }

        var actorId = userManager.GetUserId(User);
        var createdId = 0;
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var now = DateTime.UtcNow;
            var service = new Service
            {
                Name = name,
                PrimaryDomain = normalizedDomain,
                NormalizedPrimaryDomain = normalizedDomain,
                CompanyEntityId = request.CompanyEntityId,
                AlternativeServiceId = request.AlternativeServiceId,
                Protocols = TrimOrNull(request.Protocols),
                ServerId = request.ServerId,
                FrpsServerId = frpsServerId,
                DnsProviderId = request.DnsProviderId,
                IsViaFrps = request.IsViaFrps,
                IsCloudflareProxied = request.IsCloudflareProxied,
                IsAvailabilityAuditEnabled = request.IsAvailabilityAuditEnabled,
                Status = status,
                Purpose = purpose,
                AuthentikIntegrated = request.AuthentikIntegrated,
                IsSelfDeveloped = request.IsSelfDeveloped,
                Remark = TrimOrNull(request.Remark),
                IsRegistryValidated = true,
                ConcurrencyToken = Guid.NewGuid().ToString(),
                CreatedAt = now,
                UpdatedAt = now
            };

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.Services.Add(service);
            await context.SaveChangesAsync();
            changeLog.Add(nameof(Service), service.Id, "Created", null, InfrastructureChangeLogService.Snapshot(service), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            createdId = service.Id;
        });

        var reloaded = await LoadServiceAsync(createdId);
        return this.Protocol(new ServiceDetailResponse
        {
            Code = Code.JobDone,
            Message = "Service created.",
            Service = MapService(reloaded!, null)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateServiceRequest request)
    {
        var service = await context.Services.FirstOrDefaultAsync(s => s.Id == id);
        if (service == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Service not found." });
        }

        if (service.RetiredAt.HasValue)
        {
            return this.InvalidInput("Retired services cannot be edited.");
        }

        if (!string.IsNullOrWhiteSpace(request.ConcurrencyToken) &&
            !string.Equals(request.ConcurrencyToken.Trim(), service.ConcurrencyToken, StringComparison.Ordinal))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Service was modified by another request. Refresh and retry with the latest ConcurrencyToken."
            });
        }

        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return this.InvalidInput("Service name is required.");
        }

        string normalizedDomain;
        try
        {
            normalizedDomain = InfrastructureValueNormalizer.NormalizeDomain(request.PrimaryDomain);
        }
        catch (ArgumentException ex)
        {
            return this.InvalidInput(ex.Message);
        }

        if (!Enum.TryParse<ServiceStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            return this.InvalidInput($"Invalid service status '{request.Status}'. Allowed: {string.Join(", ", Enum.GetNames<ServiceStatus>())}.");
        }

        if (!Enum.TryParse<ServicePurpose>(request.Purpose.Trim(), ignoreCase: true, out var purpose))
        {
            return this.InvalidInput($"Invalid service purpose '{request.Purpose}'. Allowed: {string.Join(", ", Enum.GetNames<ServicePurpose>())}.");
        }

        if (await context.Services.AnyAsync(s => s.NormalizedPrimaryDomain == normalizedDomain && s.Id != id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A service with primary domain '{normalizedDomain}' already exists."
            });
        }

        var frpsServerId = request.IsViaFrps ? request.FrpsServerId : null;
        var validationError = await ValidateServiceRelationsAsync(
            serviceId: id,
            request.CompanyEntityId,
            request.AlternativeServiceId,
            request.ServerId,
            request.IsViaFrps,
            frpsServerId,
            request.DnsProviderId);
        if (validationError != null)
        {
            return this.InvalidInput(validationError);
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.Services.FirstAsync(s => s.Id == id);
            var before = InfrastructureChangeLogService.Snapshot(tracked);

            tracked.Name = name;
            tracked.PrimaryDomain = normalizedDomain;
            tracked.NormalizedPrimaryDomain = normalizedDomain;
            tracked.CompanyEntityId = request.CompanyEntityId;
            tracked.AlternativeServiceId = request.AlternativeServiceId;
            tracked.Protocols = TrimOrNull(request.Protocols);
            tracked.ServerId = request.ServerId;
            tracked.FrpsServerId = frpsServerId;
            tracked.DnsProviderId = request.DnsProviderId;
            tracked.IsViaFrps = request.IsViaFrps;
            tracked.IsCloudflareProxied = request.IsCloudflareProxied;
            tracked.IsAvailabilityAuditEnabled = request.IsAvailabilityAuditEnabled;
            tracked.Status = status;
            tracked.Purpose = purpose;
            tracked.AuthentikIntegrated = request.AuthentikIntegrated;
            tracked.IsSelfDeveloped = request.IsSelfDeveloped;
            tracked.Remark = TrimOrNull(request.Remark);
            tracked.IsRegistryValidated = true;
            tracked.ConcurrencyToken = Guid.NewGuid().ToString();
            tracked.UpdatedAt = DateTime.UtcNow;

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            changeLog.Add(nameof(Service), tracked.Id, "Updated", before, InfrastructureChangeLogService.Snapshot(tracked), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        var reloaded = await LoadServiceAsync(id);
        var observations = await LoadObservationsIfAuthorizedAsync();
        return this.Protocol(new ServiceDetailResponse
        {
            Code = Code.JobDone,
            Message = "Service updated.",
            Service = MapService(reloaded!, observations.GetValueOrDefault(id))
        });
    }

    [HttpPost("{id:int}/retire")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Retire(int id, [FromBody] RetireResourceRequest? request)
    {
        var service = await context.Services.FirstOrDefaultAsync(s => s.Id == id);
        if (service == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Service not found." });
        }

        if (service.RetiredAt.HasValue)
        {
            var alreadyRetired = await LoadServiceAsync(id);
            return this.Protocol(new ServiceDetailResponse
            {
                Code = Code.JobDone,
                Message = "Service is already retired.",
                Service = MapService(alreadyRetired!, null)
            });
        }

        if (!string.IsNullOrWhiteSpace(request?.ConcurrencyToken) &&
            !string.Equals(request.ConcurrencyToken.Trim(), service.ConcurrencyToken, StringComparison.Ordinal))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Service was modified by another request. Refresh and retry with the latest ConcurrencyToken."
            });
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.Services.FirstAsync(s => s.Id == id);
            var before = InfrastructureChangeLogService.Snapshot(tracked);
            var now = DateTime.UtcNow;

            tracked.Status = ServiceStatus.Retired;
            tracked.RetiredAt = now;
            tracked.RetiredByUserId = actorId;
            tracked.ConcurrencyToken = Guid.NewGuid().ToString();
            tracked.UpdatedAt = now;

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            changeLog.Add(nameof(Service), tracked.Id, "Retired", before, InfrastructureChangeLogService.Snapshot(tracked), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        var reloaded = await LoadServiceAsync(id);
        return this.Protocol(new ServiceDetailResponse
        {
            Code = Code.JobDone,
            Message = "Service retired.",
            Service = MapService(reloaded!, null)
        });
    }

    [HttpGet("dns-providers")]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> ListDnsProviders()
    {
        var providers = await context.DnsProviders
            .AsNoTracking()
            .Include(p => p.Services)
            .OrderBy(p => p.Name)
            .ToListAsync();

        return this.Protocol(new DnsProviderListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved DNS providers.",
            DnsProviders = providers.Select(p => new DnsProviderDto
            {
                Id = p.Id,
                Name = p.Name,
                Description = p.Description,
                ServiceCount = p.Services.Count
            }).ToList()
        });
    }

    [HttpPost("dns-providers")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> CreateDnsProvider([FromBody] CreateDnsProviderRequest request)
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

        if (await context.DnsProviders.AnyAsync(p => p.NormalizedName == normalized))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"DNS provider '{request.Name.Trim()}' already exists."
            });
        }

        var actorId = userManager.GetUserId(User);
        var providerName = request.Name.Trim();
        var description = TrimOrNull(request.Description);
        var createdId = 0;
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var provider = new DnsProvider
            {
                Name = providerName,
                NormalizedName = normalized,
                Description = description
            };

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.DnsProviders.Add(provider);
            await context.SaveChangesAsync();
            changeLog.Add(nameof(DnsProvider), provider.Id, "Created", null, new { provider.Name, provider.Description }, actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            createdId = provider.Id;
        });

        return this.Protocol(new DnsProviderResponse
        {
            Code = Code.JobDone,
            Message = "DNS provider created.",
            DnsProvider = new DnsProviderDto
            {
                Id = createdId,
                Name = providerName,
                Description = description,
                ServiceCount = 0
            }
        });
    }

    [HttpDelete("dns-providers/{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> DeleteDnsProvider(int id)
    {
        var provider = await context.DnsProviders.FirstOrDefaultAsync(p => p.Id == id);
        if (provider == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "DNS provider not found." });
        }

        var serviceCount = await context.Services.CountAsync(s => s.DnsProviderId == id);
        if (serviceCount > 0)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Cannot delete DNS provider '{provider.Name}' because {serviceCount} service(s) reference it."
            });
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.DnsProviders.FirstAsync(p => p.Id == id);
            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.DnsProviders.Remove(tracked);
            changeLog.Add(nameof(DnsProvider), tracked.Id, "Deleted", new { tracked.Name, tracked.Description }, null, actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "DNS provider deleted."
        });
    }

    private async Task<string?> ValidateServiceRelationsAsync(
        int? serviceId,
        int? companyEntityId,
        int? alternativeServiceId,
        int? serverId,
        bool isViaFrps,
        int? frpsServerId,
        int? dnsProviderId)
    {
        if (companyEntityId.HasValue && !await context.CompanyEntities.AnyAsync(c => c.Id == companyEntityId.Value))
        {
            return $"Company entity '{companyEntityId.Value}' does not exist.";
        }

        if (dnsProviderId.HasValue && !await context.DnsProviders.AnyAsync(p => p.Id == dnsProviderId.Value))
        {
            return $"DNS provider '{dnsProviderId.Value}' does not exist.";
        }

        if (serverId.HasValue)
        {
            var server = await context.Servers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == serverId.Value);
            if (server == null)
            {
                return $"Server '{serverId.Value}' does not exist.";
            }

            if (server.RetiredAt.HasValue)
            {
                return $"Server '{serverId.Value}' is retired and cannot host an active service.";
            }
        }

        if (isViaFrps)
        {
            if (!serverId.HasValue || !frpsServerId.HasValue)
            {
                return "A service using FRPS must specify both ServerId and FrpsServerId.";
            }

            if (serverId.Value == frpsServerId.Value)
            {
                return "ServerId and FrpsServerId must be different servers.";
            }

            var frpsServer = await context.Servers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == frpsServerId.Value);
            if (frpsServer == null)
            {
                return $"FRPS server '{frpsServerId.Value}' does not exist.";
            }

            if (frpsServer.RetiredAt.HasValue)
            {
                return $"FRPS server '{frpsServerId.Value}' is retired.";
            }
        }

        if (alternativeServiceId.HasValue)
        {
            if (serviceId.HasValue && alternativeServiceId.Value == serviceId.Value)
            {
                return "A service cannot reference itself as its alternative service.";
            }

            var alt = await context.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == alternativeServiceId.Value);
            if (alt == null)
            {
                return $"Alternative service '{alternativeServiceId.Value}' does not exist.";
            }

            if (alt.RetiredAt.HasValue)
            {
                return $"Alternative service '{alternativeServiceId.Value}' is retired.";
            }

            if (serviceId.HasValue && await WouldCreateAlternativeCycleAsync(serviceId.Value, alternativeServiceId.Value))
            {
                return "Setting this AlternativeServiceId would create a cycle in alternative services.";
            }
        }

        return null;
    }

    private async Task<bool> WouldCreateAlternativeCycleAsync(int serviceId, int candidateAlternativeId)
    {
        var links = await context.Services
            .AsNoTracking()
            .Where(s => s.AlternativeServiceId.HasValue)
            .Select(s => new { s.Id, s.AlternativeServiceId })
            .ToDictionaryAsync(s => s.Id, s => s.AlternativeServiceId!.Value);

        var visited = new HashSet<int> { serviceId };
        var current = candidateAlternativeId;
        while (true)
        {
            if (!visited.Add(current))
            {
                return true;
            }

            if (!links.TryGetValue(current, out var next))
            {
                return false;
            }

            current = next;
        }
    }

    private async Task<Dictionary<int, ServiceObservationDto>> LoadObservationsIfAuthorizedAsync()
    {
        var canViewAudit = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewServiceAudit)).Succeeded;
        if (!canViewAudit)
        {
            return new Dictionary<int, ServiceObservationDto>();
        }

        var snapshot = await serviceAuditStore.LoadSnapshotAsync(dnsAuditSnapshotCache.Current);
        if (snapshot.Report == null)
        {
            return new Dictionary<int, ServiceObservationDto>();
        }

        return snapshot.Report.Observations
            .GroupBy(o => o.ServiceId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var latest = g.OrderByDescending(x => x.ObservedAt).First();
                    return new ServiceObservationDto
                    {
                        ServiceId = latest.ServiceId,
                        Domain = latest.Domain,
                        Health = latest.Health.ToString(),
                        StatusCode = latest.StatusCode,
                        Details = latest.Details,
                        ObservedAt = latest.ObservedAt
                    };
                });
    }

    private Task<Service?> LoadServiceAsync(int id) =>
        context.Services
            .AsNoTracking()
            .Include(s => s.CompanyEntity)
            .Include(s => s.AlternativeService)
            .Include(s => s.Server)
            .Include(s => s.FrpsServer)
            .Include(s => s.DnsProvider)
            .FirstOrDefaultAsync(s => s.Id == id);

    private static ServiceDto MapService(Service service, ServiceObservationDto? observation) => new()
    {
        Id = service.Id,
        Name = service.Name,
        PrimaryDomain = service.PrimaryDomain,
        CompanyEntityId = service.CompanyEntityId,
        CompanyEntityName = service.CompanyEntity?.CompanyName,
        AlternativeServiceId = service.AlternativeServiceId,
        AlternativeServiceDomain = service.AlternativeService?.PrimaryDomain,
        Protocols = service.Protocols,
        ServerId = service.ServerId,
        ServerHostname = service.Server?.Hostname,
        FrpsServerId = service.FrpsServerId,
        FrpsServerHostname = service.FrpsServer?.Hostname,
        DnsProviderId = service.DnsProviderId,
        DnsProviderName = service.DnsProvider?.Name,
        IsViaFrps = service.IsViaFrps,
        IsCloudflareProxied = service.IsCloudflareProxied,
        IsAvailabilityAuditEnabled = service.IsAvailabilityAuditEnabled,
        Status = service.Status.ToString(),
        Purpose = service.Purpose.ToString(),
        AuthentikIntegrated = service.AuthentikIntegrated,
        IsSelfDeveloped = service.IsSelfDeveloped,
        Remark = service.Remark,
        IsRegistryValidated = service.IsRegistryValidated,
        ConcurrencyToken = service.ConcurrencyToken,
        RetiredAt = service.RetiredAt,
        RetiredByUserId = service.RetiredByUserId,
        CreatedAt = service.CreatedAt,
        UpdatedAt = service.UpdatedAt,
        LatestObservation = observation
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
