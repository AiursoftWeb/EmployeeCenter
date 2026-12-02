using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class ProviderDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int ServerCount { get; set; }
}

public sealed class DnsProviderDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int ServiceCount { get; set; }
}

public sealed class ServerDto
{
    public int Id { get; set; }
    public string? Hostname { get; set; }
    public string? ServerIp { get; set; }
    public string? Ipv6Address { get; set; }
    public string? DetailLink { get; set; }
    public string? NotesMarkdown { get; set; }
    public int? LocationId { get; set; }
    public string? LocationName { get; set; }
    public string? TechnicalOwnerId { get; set; }
    public string? TechnicalOwnerDisplayName { get; set; }
    public int? ProviderId { get; set; }
    public string? ProviderName { get; set; }
    public int? CompanyEntityId { get; set; }
    public string? CompanyEntityName { get; set; }
    public bool IsRegistryValidated { get; set; }
    public string? ConcurrencyToken { get; set; }
    public DateTime? RetiredAt { get; set; }
    public string? RetiredByUserId { get; set; }
    public int AssociatedServiceCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class ServiceObservationDto
{
    public int ServiceId { get; set; }
    public string Domain { get; set; } = string.Empty;
    public string Health { get; set; } = string.Empty;
    public int? StatusCode { get; set; }
    public string Details { get; set; } = string.Empty;
    public DateTime ObservedAt { get; set; }
}

public sealed class ServiceDto
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string PrimaryDomain { get; set; } = string.Empty;
    public int? CompanyEntityId { get; set; }
    public string? CompanyEntityName { get; set; }
    public int? AlternativeServiceId { get; set; }
    public string? AlternativeServiceDomain { get; set; }
    public string? Protocols { get; set; }
    public int? ServerId { get; set; }
    public string? ServerHostname { get; set; }
    public int? FrpsServerId { get; set; }
    public string? FrpsServerHostname { get; set; }
    public int? DnsProviderId { get; set; }
    public string? DnsProviderName { get; set; }
    public bool IsViaFrps { get; set; }
    public bool IsCloudflareProxied { get; set; }
    public bool IsAvailabilityAuditEnabled { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public bool AuthentikIntegrated { get; set; }
    public bool IsSelfDeveloped { get; set; }
    public string? Remark { get; set; }
    public bool IsRegistryValidated { get; set; }
    public string? ConcurrencyToken { get; set; }
    public DateTime? RetiredAt { get; set; }
    public string? RetiredByUserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public ServiceObservationDto? LatestObservation { get; set; }
}

public sealed class InfrastructureCountBucketDto
{
    public string Label { get; set; } = string.Empty;
    public int Count { get; set; }
}

public sealed class InfrastructureDataQualityIssueDto
{
    public string Severity { get; set; } = string.Empty;
    public string ResourceType { get; set; } = string.Empty;
    public int ResourceId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class DomainAliasDto
{
    public int Id { get; set; }
    public string Domain { get; set; } = string.Empty;
    public int TargetServiceId { get; set; }
    public string? TargetServiceDomain { get; set; }
    public string? TargetServiceName { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? TargetUrl { get; set; }
    public bool? IsHealthy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class DnsAuditIssueDto
{
    public string Type { get; set; } = string.Empty;
    public string CheckName { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public int? ServiceId { get; set; }
    public int? DomainAliasId { get; set; }
}

public sealed class ServiceAuditRunDto
{
    public long Id { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime RequestedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? RequestedByUserId { get; set; }
    public string? ErrorMessage { get; set; }
    public int ZoneCount { get; set; }
    public int RecordCount { get; set; }
    public int AuditedHostnameCount { get; set; }
    public int AvailabilityCheckedCount { get; set; }
    public int AvailabilityHealthyCount { get; set; }
    public int CriticalCount { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public int InfoCount { get; set; }
}

public sealed class DnsAuditReportDto
{
    public DateTime GeneratedAt { get; set; }
    public int ZoneCount { get; set; }
    public int RecordCount { get; set; }
    public int AuditedHostnameCount { get; set; }
    public int AvailabilityCheckedCount { get; set; }
    public int AvailabilityHealthyCount { get; set; }
    public int CriticalCount { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public int InfoCount { get; set; }
    public List<DnsAuditIssueDto> Issues { get; set; } = [];
    public List<ServiceObservationDto> Observations { get; set; } = [];
}

public sealed class ServerListResponse : AiurResponse
{
    public List<ServerDto> Servers { get; set; } = [];
}

public sealed class ServerDetailResponse : AiurResponse
{
    public ServerDto Server { get; set; } = new();
}

public sealed class ProviderListResponse : AiurResponse
{
    public List<ProviderDto> Providers { get; set; } = [];
}

public sealed class ProviderResponse : AiurResponse
{
    public ProviderDto Provider { get; set; } = new();
}

public sealed class DnsProviderListResponse : AiurResponse
{
    public List<DnsProviderDto> DnsProviders { get; set; } = [];
}

public sealed class DnsProviderResponse : AiurResponse
{
    public DnsProviderDto DnsProvider { get; set; } = new();
}

public sealed class ServiceListResponse : AiurResponse
{
    public List<ServiceDto> Services { get; set; } = [];
}

public sealed class ServiceDetailResponse : AiurResponse
{
    public ServiceDto Service { get; set; } = new();
}

public sealed class ServiceSummaryResponse : AiurResponse
{
    public int TotalServices { get; set; }
    public int RunningServices { get; set; }
    public int AssignedServices { get; set; }
    public int CloudflareProxiedServices { get; set; }
    public int FrpsServices { get; set; }
    public int AuthentikIntegratedServices { get; set; }
    public int SelfDevelopedServices { get; set; }
    public int ActiveServerCount { get; set; }
    public int ActiveLocationCount { get; set; }
    public double? OperationalPercentage { get; set; }
    public int? DnsAuditCriticalCount { get; set; }
    public int? DnsAuditErrorCount { get; set; }
    public int? DnsAuditWarningCount { get; set; }
    public DateTime? DnsAuditGeneratedAt { get; set; }
    public List<InfrastructureCountBucketDto> ServerDistribution { get; set; } = [];
    public List<InfrastructureCountBucketDto> LocationDistribution { get; set; } = [];
    public List<InfrastructureCountBucketDto> DnsProviderDistribution { get; set; } = [];
    public List<InfrastructureCountBucketDto> StatusDistribution { get; set; } = [];
    public List<InfrastructureCountBucketDto> PurposeDistribution { get; set; } = [];
}

public sealed class InfrastructureDataQualityResponse : AiurResponse
{
    public List<InfrastructureDataQualityIssueDto> Issues { get; set; } = [];
}

public sealed class DomainAliasListResponse : AiurResponse
{
    public List<DomainAliasDto> DomainAliases { get; set; } = [];
    public bool CanViewAudit { get; set; }
    public List<string> AvailableSourceDomains { get; set; } = [];
    public int HealthyAliasCount { get; set; }
    public int UnhealthyAliasCount { get; set; }
    public int PendingAliasCount { get; set; }
    public DateTime? LastSuccessfulAuditAt { get; set; }
}

public sealed class DomainAliasDetailResponse : AiurResponse
{
    public DomainAliasDto DomainAlias { get; set; } = new();
}

public sealed class ServiceAuditStatusResponse : AiurResponse
{
    public bool IsInitialized { get; set; }
    public bool IsConfigured { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime? LastAttemptedAt { get; set; }
    public DateTime? LastSuccessfulAt { get; set; }
    public DnsAuditReportDto? Report { get; set; }
    public List<ServiceAuditRunDto> RecentRuns { get; set; } = [];
}

public sealed class ServiceAuditSettingsResponse : AiurResponse
{
    public bool AuditAllZones { get; set; } = true;
    public List<string> IncludedZones { get; set; } = [];
    public List<string> ExcludedDomains { get; set; } = [];
    public bool IsOverriddenByConfig { get; set; }
    public bool ZonesUnavailable { get; set; }
    public List<string> AvailableZones { get; set; } = [];
    public List<string> AvailableDomains { get; set; } = [];
}

public sealed class TriggerServiceAuditResponse : AiurResponse
{
    public long RunId { get; set; }
}

public sealed class CreateServerRequest
{
    [MaxLength(100)]
    public string? Hostname { get; set; }

    [MaxLength(100)]
    public string? ServerIp { get; set; }

    [MaxLength(100)]
    public string? Ipv6Address { get; set; }

    [MaxLength(500)]
    public string? DetailLink { get; set; }

    [MaxLength(50000)]
    public string? NotesMarkdown { get; set; }

    public int? LocationId { get; set; }

    [MaxLength(255)]
    public string? TechnicalOwnerId { get; set; }

    public int? ProviderId { get; set; }
    public int? CompanyEntityId { get; set; }
}

public sealed class UpdateServerRequest
{
    [MaxLength(100)]
    public string? Hostname { get; set; }

    [MaxLength(100)]
    public string? ServerIp { get; set; }

    [MaxLength(100)]
    public string? Ipv6Address { get; set; }

    [MaxLength(500)]
    public string? DetailLink { get; set; }

    [MaxLength(50000)]
    public string? NotesMarkdown { get; set; }

    public int? LocationId { get; set; }

    [MaxLength(255)]
    public string? TechnicalOwnerId { get; set; }

    public int? ProviderId { get; set; }
    public int? CompanyEntityId { get; set; }

    [MaxLength(36)]
    public string? ConcurrencyToken { get; set; }
}

public sealed class RetireResourceRequest
{
    [MaxLength(36)]
    public string? ConcurrencyToken { get; set; }
}

public sealed class CreateProviderRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;
}

public sealed class CreateDnsProviderRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? Description { get; set; }
}

public sealed class CreateServiceRequest
{
    [Required]
    [MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(255)]
    public string PrimaryDomain { get; set; } = string.Empty;

    public int? CompanyEntityId { get; set; }
    public int? AlternativeServiceId { get; set; }

    [MaxLength(100)]
    public string? Protocols { get; set; }

    public int? ServerId { get; set; }
    public int? FrpsServerId { get; set; }
    public int? DnsProviderId { get; set; }
    public bool IsViaFrps { get; set; }
    public bool IsCloudflareProxied { get; set; }
    public bool IsAvailabilityAuditEnabled { get; set; } = true;
    public string Status { get; set; } = "Running";
    public string Purpose { get; set; } = "Global";
    public bool AuthentikIntegrated { get; set; }
    public bool IsSelfDeveloped { get; set; }

    [MaxLength(1000)]
    public string? Remark { get; set; }
}

public sealed class UpdateServiceRequest
{
    [Required]
    [MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(255)]
    public string PrimaryDomain { get; set; } = string.Empty;

    public int? CompanyEntityId { get; set; }
    public int? AlternativeServiceId { get; set; }

    [MaxLength(100)]
    public string? Protocols { get; set; }

    public int? ServerId { get; set; }
    public int? FrpsServerId { get; set; }
    public int? DnsProviderId { get; set; }
    public bool IsViaFrps { get; set; }
    public bool IsCloudflareProxied { get; set; }
    public bool IsAvailabilityAuditEnabled { get; set; } = true;
    public string Status { get; set; } = "Running";
    public string Purpose { get; set; } = "Global";
    public bool AuthentikIntegrated { get; set; }
    public bool IsSelfDeveloped { get; set; }

    [MaxLength(1000)]
    public string? Remark { get; set; }

    [MaxLength(36)]
    public string? ConcurrencyToken { get; set; }
}

public sealed class CreateDomainAliasRequest
{
    [Required]
    [MaxLength(255)]
    public string Domain { get; set; } = string.Empty;

    [Required]
    public int TargetServiceId { get; set; }

    public string Type { get; set; } = "HttpRedirect";

    [MaxLength(2048)]
    public string? TargetUrl { get; set; }
}

public sealed class UpdateDomainAliasRequest
{
    [Required]
    public int TargetServiceId { get; set; }

    public string Type { get; set; } = "HttpRedirect";

    [MaxLength(2048)]
    public string? TargetUrl { get; set; }
}

public sealed class UpdateServiceAuditSettingsRequest
{
    public bool AuditAllZones { get; set; } = true;
    public List<string> IncludedZones { get; set; } = [];
    public List<string> ExcludedDomains { get; set; } = [];
}
