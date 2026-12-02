using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.DnsAuditViewModels;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.BackgroundJobs;
using Aiursoft.EmployeeCenter.Services.DnsAudit;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/domain-aliases")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class DomainAliasesApiController(
    EmployeeCenterDbContext context,
    DnsAuditSnapshotCache snapshotCache,
    ServiceAuditStore auditStore,
    IAuthorizationService authorizationService,
    InfrastructureChangeLogService changeLog,
    UserManager<User> userManager,
    BackgroundJobRegistry jobRegistry) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> List()
    {
        var aliases = await context.DomainAliases
            .AsNoTracking()
            .Include(a => a.TargetService)
            .OrderBy(a => a.Domain)
            .ToListAsync();

        var canViewAudit = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewServiceAudit)).Succeeded;
        var snapshot = canViewAudit
            ? await auditStore.LoadSnapshotAsync(snapshotCache.Current)
            : new DnsAuditSnapshot();

        var failedAliasIds = snapshot.Report?.Issues
            .Where(i => i.Type == DnsAuditIssueType.DomainAliasRedirectMismatch)
            .Select(i => i.DomainAliasId)
            .OfType<int>()
            .ToHashSet() ?? [];

        var auditedAliases = snapshot.LastSuccessfulAt.HasValue
            ? aliases.Where(a => a.UpdatedAt <= snapshot.LastSuccessfulAt.Value).ToList()
            : [];

        var availableSourceDomains = canViewAudit
            ? await LoadAvailableSourceDomainsAsync(snapshot)
            : [];

        return this.Protocol(new DomainAliasListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved domain aliases.",
            CanViewAudit = canViewAudit,
            AvailableSourceDomains = availableSourceDomains,
            HealthyAliasCount = auditedAliases.Count(a => !failedAliasIds.Contains(a.Id)),
            UnhealthyAliasCount = auditedAliases.Count(a => failedAliasIds.Contains(a.Id)),
            PendingAliasCount = aliases.Count - auditedAliases.Count,
            LastSuccessfulAuditAt = snapshot.LastSuccessfulAt,
            DomainAliases = aliases.Select(a => MapAlias(a, snapshot.LastSuccessfulAt, failedAliasIds)).ToList()
        });
    }

    [HttpGet("{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanViewInfrastructure)]
    public async Task<IActionResult> Get(int id)
    {
        var alias = await LoadAliasAsync(id);
        if (alias == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Domain alias not found." });
        }

        var canViewAudit = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewServiceAudit)).Succeeded;
        DateTime? lastSuccessfulAt = null;
        HashSet<int> failedAliasIds = [];
        if (canViewAudit)
        {
            var snapshot = await auditStore.LoadSnapshotAsync(snapshotCache.Current);
            lastSuccessfulAt = snapshot.LastSuccessfulAt;
            failedAliasIds = snapshot.Report?.Issues
                .Where(i => i.Type == DnsAuditIssueType.DomainAliasRedirectMismatch)
                .Select(i => i.DomainAliasId)
                .OfType<int>()
                .ToHashSet() ?? [];
        }

        return this.Protocol(new DomainAliasDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved domain alias details.",
            DomainAlias = MapAlias(alias, lastSuccessfulAt, failedAliasIds)
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    [Authorize(Policy = AppPermissionNames.CanViewServiceAudit)]
    public async Task<IActionResult> Create([FromBody] CreateDomainAliasRequest request)
    {
        var domain = DnsAuditAnalyzer.NormalizeDomain(request.Domain);
        if (string.IsNullOrWhiteSpace(domain))
        {
            return this.InvalidInput("Domain is required.");
        }

        if (!Enum.TryParse<DomainAliasType>(request.Type.Trim(), ignoreCase: true, out var aliasType))
        {
            return this.InvalidInput($"Invalid domain alias type '{request.Type}'. Allowed: {string.Join(", ", Enum.GetNames<DomainAliasType>())}.");
        }

        var snapshot = await auditStore.LoadSnapshotAsync(snapshotCache.Current);
        var availableDomains = await LoadAvailableSourceDomainsAsync(snapshot);
        if (!availableDomains.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            return this.InvalidInput(
                "This hostname is not a current Unknown DNS finding. Run the service audit before registering it as a domain alias.");
        }

        if (await context.DomainAliases.AnyAsync(a => a.Domain == domain))
        {
            return this.Protocol(new AiurResponse { Code = Code.Conflict, Message = $"Domain '{domain}' is already registered as a domain alias." });
        }

        if (await context.Services.AnyAsync(s => s.PrimaryDomain == domain || s.NormalizedPrimaryDomain == domain))
        {
            return this.Protocol(new AiurResponse { Code = Code.Conflict, Message = $"Domain '{domain}' is already registered as a service." });
        }

        var targetService = await context.Services
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == request.TargetServiceId && s.RetiredAt == null);

        var (normalizedTargetUrl, targetError) = ValidateAndNormalizeTarget(domain, aliasType, request.TargetUrl, targetService);
        if (targetError != null)
        {
            return this.InvalidInput(targetError);
        }

        var actorId = userManager.GetUserId(User);
        var createdId = 0;
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var now = DateTime.UtcNow;
            var alias = new DomainAlias
            {
                Domain = domain,
                TargetServiceId = request.TargetServiceId,
                Type = aliasType,
                TargetUrl = normalizedTargetUrl,
                CreatedAt = now,
                UpdatedAt = now
            };

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.DomainAliases.Add(alias);
            await context.SaveChangesAsync();
            changeLog.Add(nameof(DomainAlias), alias.Id, "Created", null, SnapshotAlias(alias), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            createdId = alias.Id;
        });

        jobRegistry.TriggerNow(nameof(DnsAuditJob));

        var reloaded = await LoadAliasAsync(createdId);
        return this.Protocol(new DomainAliasDetailResponse
        {
            Code = Code.JobDone,
            Message = "Domain alias created.",
            DomainAlias = MapAlias(reloaded!, null, [])
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateDomainAliasRequest request)
    {
        var alias = await context.DomainAliases.FirstOrDefaultAsync(a => a.Id == id);
        if (alias == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Domain alias not found." });
        }

        if (!Enum.TryParse<DomainAliasType>(request.Type.Trim(), ignoreCase: true, out var aliasType))
        {
            return this.InvalidInput($"Invalid domain alias type '{request.Type}'. Allowed: {string.Join(", ", Enum.GetNames<DomainAliasType>())}.");
        }

        var targetService = await context.Services
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == request.TargetServiceId && s.RetiredAt == null);

        var (normalizedTargetUrl, targetError) = ValidateAndNormalizeTarget(alias.Domain, aliasType, request.TargetUrl, targetService);
        if (targetError != null)
        {
            return this.InvalidInput(targetError);
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.DomainAliases.FirstAsync(a => a.Id == id);
            var before = SnapshotAlias(tracked);

            tracked.TargetServiceId = request.TargetServiceId;
            tracked.Type = aliasType;
            tracked.TargetUrl = normalizedTargetUrl;
            tracked.UpdatedAt = DateTime.UtcNow;

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            changeLog.Add(nameof(DomainAlias), tracked.Id, "Updated", before, SnapshotAlias(tracked), actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        jobRegistry.TriggerNow(nameof(DnsAuditJob));

        var reloaded = await LoadAliasAsync(id);
        return this.Protocol(new DomainAliasDetailResponse
        {
            Code = Code.JobDone,
            Message = "Domain alias updated.",
            DomainAlias = MapAlias(reloaded!, null, [])
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> Delete(int id)
    {
        var alias = await context.DomainAliases.FirstOrDefaultAsync(a => a.Id == id);
        if (alias == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Domain alias not found." });
        }

        var actorId = userManager.GetUserId(User);
        var attempt = 0;
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) context.ChangeTracker.Clear();
            var tracked = await context.DomainAliases.FirstAsync(a => a.Id == id);
            var before = SnapshotAlias(tracked);

            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync()
                : null;
            context.DomainAliases.Remove(tracked);
            changeLog.Add(nameof(DomainAlias), tracked.Id, "Deleted", before, null, actorId);
            await context.SaveChangesAsync();
            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        });

        jobRegistry.TriggerNow(nameof(DnsAuditJob));

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "Domain alias deleted."
        });
    }

    private async Task<List<string>> LoadAvailableSourceDomainsAsync(DnsAuditSnapshot snapshot)
    {
        if (snapshot.Report == null)
        {
            return [];
        }

        var registeredServices = (await context.Services
                .AsNoTracking()
                .Select(s => s.PrimaryDomain)
                .ToListAsync())
            .Select(DnsAuditAnalyzer.NormalizeDomain)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var registeredAliases = (await context.DomainAliases
                .AsNoTracking()
                .Select(a => a.Domain)
                .ToListAsync())
            .Select(DnsAuditAnalyzer.NormalizeDomain)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return snapshot.Report.Issues
            .Where(i => i.Type == DnsAuditIssueType.UnknownDns)
            .Select(i => DnsAuditAnalyzer.NormalizeDomain(i.Domain))
            .Where(d => d.Length > 0 && !registeredServices.Contains(d) && !registeredAliases.Contains(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static (string? NormalizedTargetUrl, string? Error) ValidateAndNormalizeTarget(
        string aliasDomain,
        DomainAliasType aliasType,
        string? rawTargetUrl,
        Service? targetService)
    {
        if (targetService == null)
        {
            return (null, "Target service does not exist or is retired.");
        }

        var targetDomain = DnsAuditAnalyzer.NormalizeDomain(targetService.PrimaryDomain);
        if (string.Equals(aliasDomain, targetDomain, StringComparison.OrdinalIgnoreCase))
        {
            return (null, "A domain alias cannot target a service with the same hostname.");
        }

        if (aliasType == DomainAliasType.Cname)
        {
            return (null, null);
        }

        if (string.IsNullOrWhiteSpace(rawTargetUrl))
        {
            return (null, "TargetUrl is required when alias type is HttpRedirect.");
        }

        if (!DomainAliasRedirectEvaluator.TryNormalizeTargetUrl(rawTargetUrl, out var normalizedUrl, out var urlError))
        {
            return (null, urlError);
        }

        var uri = new Uri(normalizedUrl);
        var urlHost = DnsAuditAnalyzer.NormalizeDomain(uri.IdnHost);
        if (!string.Equals(urlHost, targetDomain, StringComparison.OrdinalIgnoreCase))
        {
            return (null, $"TargetUrl host '{urlHost}' must match the target service primary domain '{targetDomain}'.");
        }

        return (normalizedUrl, null);
    }

    private Task<DomainAlias?> LoadAliasAsync(int id) =>
        context.DomainAliases
            .AsNoTracking()
            .Include(a => a.TargetService)
            .FirstOrDefaultAsync(a => a.Id == id);

    private static object SnapshotAlias(DomainAlias alias) => new
    {
        alias.Domain,
        alias.TargetServiceId,
        alias.Type,
        alias.TargetUrl
    };

    private static DomainAliasDto MapAlias(DomainAlias alias, DateTime? lastSuccessfulAuditAt, HashSet<int> failedAliasIds)
    {
        bool? isHealthy = null;
        if (lastSuccessfulAuditAt.HasValue && alias.UpdatedAt <= lastSuccessfulAuditAt.Value)
        {
            isHealthy = !failedAliasIds.Contains(alias.Id);
        }

        return new DomainAliasDto
        {
            Id = alias.Id,
            Domain = alias.Domain,
            TargetServiceId = alias.TargetServiceId,
            TargetServiceDomain = alias.TargetService?.PrimaryDomain,
            TargetServiceName = alias.TargetService?.Name,
            Type = alias.Type.ToString(),
            TargetUrl = alias.TargetUrl,
            IsHealthy = isHealthy,
            CreatedAt = alias.CreatedAt,
            UpdatedAt = alias.UpdatedAt
        };
    }
}
