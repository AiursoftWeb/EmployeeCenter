using System.Text.Json;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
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

[Route("api/v1/service-audit")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ServiceAuditApiController(
    DnsAuditSnapshotCache snapshotCache,
    ServiceAuditStore auditStore,
    UserManager<User> userManager,
    BackgroundJobRegistry jobRegistry,
    GlobalSettingsService settingsService,
    EmployeeCenterDbContext dbContext,
    CloudflareDnsAuditService cloudflareAudit,
    ILogger<ServiceAuditApiController> logger) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanViewServiceAudit)]
    public async Task<IActionResult> Status([FromQuery] int historyCount = 20)
    {
        var clamped = Math.Clamp(historyCount, 1, 100);
        var snapshot = await auditStore.LoadSnapshotAsync(snapshotCache.Current);
        var runs = await auditStore.LoadHistoryAsync(clamped);

        return this.Protocol(new ServiceAuditStatusResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved service audit status.",
            IsInitialized = snapshot.IsInitialized,
            IsConfigured = snapshot.IsConfigured,
            ErrorMessage = snapshot.ErrorMessage,
            LastAttemptedAt = snapshot.LastAttemptedAt,
            LastSuccessfulAt = snapshot.LastSuccessfulAt,
            Report = snapshot.Report == null
                ? null
                : new DnsAuditReportDto
                {
                    GeneratedAt = snapshot.Report.GeneratedAt,
                    ZoneCount = snapshot.Report.ZoneCount,
                    RecordCount = snapshot.Report.RecordCount,
                    AuditedHostnameCount = snapshot.Report.AuditedHostnameCount,
                    AvailabilityCheckedCount = snapshot.Report.AvailabilityCheckedCount,
                    AvailabilityHealthyCount = snapshot.Report.AvailabilityHealthyCount,
                    CriticalCount = snapshot.Report.CriticalCount,
                    ErrorCount = snapshot.Report.ErrorCount,
                    WarningCount = snapshot.Report.WarningCount,
                    InfoCount = snapshot.Report.InfoCount,
                    Issues = snapshot.Report.Issues.Select(i => new DnsAuditIssueDto
                    {
                        Type = i.Type.ToString(),
                        CheckName = i.CheckName,
                        Severity = i.Severity.ToString(),
                        Domain = i.Domain,
                        Details = i.Details,
                        ServiceId = i.ServiceId,
                        DomainAliasId = i.DomainAliasId
                    }).ToList(),
                    Observations = snapshot.Report.Observations.Select(o => new ServiceObservationDto
                    {
                        ServiceId = o.ServiceId,
                        Domain = o.Domain,
                        Health = o.Health.ToString(),
                        StatusCode = o.StatusCode,
                        Details = o.Details,
                        ObservedAt = o.ObservedAt
                    }).ToList()
                },
            RecentRuns = runs.Select(r => new ServiceAuditRunDto
            {
                Id = r.Id,
                Status = r.Status.ToString(),
                RequestedAt = r.RequestedAt,
                StartedAt = r.StartedAt,
                CompletedAt = r.CompletedAt,
                RequestedByUserId = r.RequestedByUserId,
                ErrorMessage = r.ErrorMessage,
                ZoneCount = r.ZoneCount,
                RecordCount = r.RecordCount,
                AuditedHostnameCount = r.AuditedHostnameCount,
                AvailabilityCheckedCount = r.AvailabilityCheckedCount,
                AvailabilityHealthyCount = r.AvailabilityHealthyCount,
                CriticalCount = r.CriticalCount,
                ErrorCount = r.ErrorCount,
                WarningCount = r.WarningCount,
                InfoCount = r.InfoCount
            }).ToList()
        });
    }

    [HttpGet("settings")]
    [Authorize(Policy = AppPermissionNames.CanViewServiceAudit)]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> GetSettings()
    {
        var savedScope = ServiceAuditScope.Deserialize(await settingsService.GetSettingValueAsync(SettingsMap.ServiceAuditScope));
        var isOverridden = settingsService.IsOverriddenByConfig(SettingsMap.ServiceAuditScope);

        string[] zones = [];
        var zonesUnavailable = false;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                zones = await cloudflareAudit.GetZoneNamesAsync(timeout.Token);
            }
            catch (Exception ex) when (ex is CloudflareDnsAuditException or HttpRequestException or OperationCanceledException)
            {
                if (HttpContext.RequestAborted.IsCancellationRequested)
                {
                    throw;
                }

                zonesUnavailable = true;
                logger.LogWarning("Cloudflare zones could not be loaded for API audit settings ({ErrorType}).", ex.GetType().Name);
            }
        }

        var snapshot = await auditStore.LoadSnapshotAsync(snapshotCache.Current);
        var domains = await dbContext.Services
            .AsNoTracking()
            .Where(s => s.RetiredAt == null)
            .Select(s => s.PrimaryDomain)
            .ToListAsync(HttpContext.RequestAborted);
        domains.AddRange(await dbContext.DomainAliases
            .AsNoTracking()
            .Select(a => a.Domain)
            .ToListAsync(HttpContext.RequestAborted));
        domains.AddRange(snapshot.Report?.Issues.Select(i => i.Domain) ?? []);
        domains.AddRange(snapshot.Report?.Observations.Select(o => o.Domain) ?? []);

        var availableZones = zones
            .Concat(savedScope.IncludedZones)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(z => z, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var availableDomains = domains
            .Concat(availableZones)
            .Concat(savedScope.ExcludedDomains)
            .Select(DnsAuditAnalyzer.NormalizeDomain)
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return this.Protocol(new ServiceAuditSettingsResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved service audit settings.",
            AuditAllZones = savedScope.AuditAllZones,
            IncludedZones = savedScope.IncludedZones.ToList(),
            ExcludedDomains = savedScope.ExcludedDomains.ToList(),
            IsOverriddenByConfig = isOverridden,
            ZonesUnavailable = zonesUnavailable,
            AvailableZones = availableZones,
            AvailableDomains = availableDomains
        });
    }

    [HttpPut("settings")]
    [Authorize(Policy = AppPermissionNames.CanViewServiceAudit)]
    [Authorize(Policy = AppPermissionNames.CanManageInfrastructure)]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateServiceAuditSettingsRequest request)
    {
        if (settingsService.IsOverriddenByConfig(SettingsMap.ServiceAuditScope))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Service audit scope is overridden by configuration and cannot be modified via API."
            });
        }

        if (request.IncludedZones.Count > 500 || request.ExcludedDomains.Count > 500)
        {
            return this.InvalidInput("IncludedZones and ExcludedDomains may each contain at most 500 domains.");
        }

        ServiceAuditScope normalized;
        try
        {
            var included = ServiceAuditScope.ParseDomains(string.Join('\n', request.IncludedZones));
            var excluded = ServiceAuditScope.ParseDomains(string.Join('\n', request.ExcludedDomains));
            if (!request.AuditAllZones && included.Length == 0)
            {
                return this.InvalidInput("At least one included zone is required when AuditAllZones is false.");
            }

            normalized = new ServiceAuditScope
            {
                AuditAllZones = request.AuditAllZones,
                IncludedZones = included,
                ExcludedDomains = excluded
            };
        }
        catch (ArgumentException ex)
        {
            return this.InvalidInput(ex.Message);
        }

        await settingsService.UpdateSettingAsync(SettingsMap.ServiceAuditScope, JsonSerializer.Serialize(normalized));

        return this.Protocol(new ServiceAuditSettingsResponse
        {
            Code = Code.JobDone,
            Message = "Service audit settings updated.",
            AuditAllZones = normalized.AuditAllZones,
            IncludedZones = normalized.IncludedZones.ToList(),
            ExcludedDomains = normalized.ExcludedDomains.ToList(),
            IsOverriddenByConfig = false
        });
    }

    [HttpPost("refresh")]
    [Authorize(Policy = AppPermissionNames.CanRunServiceAudit)]
    public async Task<IActionResult> Refresh()
    {
        var runId = await auditStore.QueueAsync(userManager.GetUserId(User), HttpContext.RequestAborted);
        jobRegistry.TriggerNow(nameof(DnsAuditJob));

        return this.Protocol(new TriggerServiceAuditResponse
        {
            Code = Code.JobDone,
            Message = "Service audit run queued.",
            RunId = runId
        });
    }
}
