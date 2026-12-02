using Aiursoft.AiurProtocol;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.SDK;

public sealed partial class EmployeeCenterApiClient
{
    // ---- Physical Assets ----

    public async Task<AssetListResponse> ListMyAssetsAsync(CancellationToken cancellationToken = default) =>
        await http.Get<AssetListResponse>(
            Endpoint("/api/v1/assets/mine"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetDetailResponse> GetMyAssetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await http.Get<AssetDetailResponse>(
            Endpoint($"/api/v1/assets/mine/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetDetailResponse> ConfirmMyAssetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await http.Post<AssetDetailResponse>(
            Endpoint($"/api/v1/assets/mine/{id}/confirm"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetDetailResponse> RejectMyAssetAsync(
        Guid id,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return await http.Post<AssetDetailResponse>(
            Endpoint($"/api/v1/assets/mine/{id}/reject"),
            new AiurApiPayload(new RejectAssetRequest { Reason = reason }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AssetListResponse> ListAssetsAsync(
        int? companyEntityId = null,
        string? status = null,
        string? assigneeId = null,
        int? locationId = null,
        string? search = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<AssetListResponse>(
            Endpoint("/api/v1/assets", new
            {
                companyEntityId,
                status = string.IsNullOrWhiteSpace(status) ? null : status.Trim(),
                assigneeId = string.IsNullOrWhiteSpace(assigneeId) ? null : assigneeId.Trim(),
                locationId,
                search = string.IsNullOrWhiteSpace(search) ? null : search.Trim()
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetDetailResponse> GetAssetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await http.Get<AssetDetailResponse>(
            Endpoint($"/api/v1/assets/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetDetailResponse> CreateAssetAsync(
        CreateAssetRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<AssetDetailResponse>(
            Endpoint("/api/v1/assets"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AssetDetailResponse> UpdateAssetAsync(
        Guid id,
        UpdateAssetRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<AssetDetailResponse>(
            Endpoint($"/api/v1/assets/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AssetDetailResponse> AssignAssetAsync(
        Guid id,
        AssignAssetRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<AssetDetailResponse>(
            Endpoint($"/api/v1/assets/{id}/assign"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AssetDetailResponse> ReturnAssetAsync(
        Guid id,
        ReturnAssetRequest? request = null,
        CancellationToken cancellationToken = default) =>
        await http.Post<AssetDetailResponse>(
            Endpoint($"/api/v1/assets/{id}/return"),
            new AiurApiPayload(request ?? new ReturnAssetRequest()),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetCategoryListResponse> ListAssetCategoriesAsync(CancellationToken cancellationToken = default) =>
        await http.Get<AssetCategoryListResponse>(
            Endpoint("/api/v1/assets/categories"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetCategoryResponse> CreateAssetCategoryAsync(
        CreateAssetCategoryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<AssetCategoryResponse>(
            Endpoint("/api/v1/assets/categories"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteAssetCategoryAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/assets/categories/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetModelListResponse> ListAssetModelsAsync(CancellationToken cancellationToken = default) =>
        await http.Get<AssetModelListResponse>(
            Endpoint("/api/v1/assets/models"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AssetModelResponse> CreateAssetModelAsync(
        CreateAssetModelRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<AssetModelResponse>(
            Endpoint("/api/v1/assets/models"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<LocationListResponse> ListLocationsAsync(CancellationToken cancellationToken = default) =>
        await http.Get<LocationListResponse>(
            Endpoint("/api/v1/assets/locations"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LocationResponse> CreateLocationAsync(
        CreateLocationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<LocationResponse>(
            Endpoint("/api/v1/assets/locations"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<VendorListResponse> ListVendorsAsync(CancellationToken cancellationToken = default) =>
        await http.Get<VendorListResponse>(
            Endpoint("/api/v1/assets/vendors"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<VendorResponse> CreateVendorAsync(
        CreateVendorRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<VendorResponse>(
            Endpoint("/api/v1/assets/vendors"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Intangible Assets ----

    public async Task<MyIntangibleAssetsResponse> ListMyIntangibleAssetsAsync(CancellationToken cancellationToken = default) =>
        await http.Get<MyIntangibleAssetsResponse>(
            Endpoint("/api/v1/intangible-assets/mine"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<IntangibleAssetDetailResponse> GetMyIntangibleAssetAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        await http.Get<IntangibleAssetDetailResponse>(
            Endpoint($"/api/v1/intangible-assets/mine/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<IntangibleAssetListResponse> ListIntangibleAssetsAsync(
        int? companyEntityId = null,
        string? type = null,
        string? status = null,
        string? assigneeId = null,
        string? search = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<IntangibleAssetListResponse>(
            Endpoint("/api/v1/intangible-assets", new
            {
                companyEntityId,
                type = string.IsNullOrWhiteSpace(type) ? null : type.Trim(),
                status = string.IsNullOrWhiteSpace(status) ? null : status.Trim(),
                assigneeId = string.IsNullOrWhiteSpace(assigneeId) ? null : assigneeId.Trim(),
                search = string.IsNullOrWhiteSpace(search) ? null : search.Trim()
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<IntangibleAssetDetailResponse> GetIntangibleAssetAsync(
        Guid id,
        bool includePassword = false,
        CancellationToken cancellationToken = default) =>
        await http.Get<IntangibleAssetDetailResponse>(
            Endpoint($"/api/v1/intangible-assets/{id}", new { includePassword }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<IntangibleAssetDetailResponse> CreateIntangibleAssetAsync(
        CreateIntangibleAssetRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<IntangibleAssetDetailResponse>(
            Endpoint("/api/v1/intangible-assets"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<IntangibleAssetDetailResponse> UpdateIntangibleAssetAsync(
        Guid id,
        UpdateIntangibleAssetRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<IntangibleAssetDetailResponse>(
            Endpoint($"/api/v1/intangible-assets/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<IntangibleAssetDetailResponse> AssignIntangibleAssetAsync(
        Guid id,
        string assigneeId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assigneeId);
        return await http.Post<IntangibleAssetDetailResponse>(
            Endpoint($"/api/v1/intangible-assets/{id}/assign"),
            new AiurApiPayload(new AssignIntangibleAssetRequest { AssigneeId = assigneeId }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteIntangibleAssetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/intangible-assets/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Servers & Providers ----

    public async Task<ServerListResponse> ListServersAsync(
        bool includeRetired = false,
        CancellationToken cancellationToken = default) =>
        await http.Get<ServerListResponse>(
            Endpoint("/api/v1/servers", new { includeRetired }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ServerDetailResponse> GetServerAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Get<ServerDetailResponse>(
            Endpoint($"/api/v1/servers/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ServerDetailResponse> CreateServerAsync(
        CreateServerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<ServerDetailResponse>(
            Endpoint("/api/v1/servers"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ServerDetailResponse> UpdateServerAsync(
        int id,
        UpdateServerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<ServerDetailResponse>(
            Endpoint($"/api/v1/servers/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ServerDetailResponse> RetireServerAsync(
        int id,
        string? concurrencyToken = null,
        CancellationToken cancellationToken = default) =>
        await http.Post<ServerDetailResponse>(
            Endpoint($"/api/v1/servers/{id}/retire"),
            new AiurApiPayload(new RetireResourceRequest { ConcurrencyToken = concurrencyToken }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ProviderListResponse> ListProvidersAsync(CancellationToken cancellationToken = default) =>
        await http.Get<ProviderListResponse>(
            Endpoint("/api/v1/servers/providers"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ProviderResponse> CreateProviderAsync(
        CreateProviderRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<ProviderResponse>(
            Endpoint("/api/v1/servers/providers"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteProviderAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/servers/providers/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Services & DNS Providers ----

    public async Task<ServiceSummaryResponse> GetServiceSummaryAsync(
        int? serverId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ServiceSummaryResponse>(
            Endpoint("/api/v1/services/summary", new { serverId }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ServiceListResponse> ListServicesAsync(
        int? serverId = null,
        bool includeRetired = false,
        string? status = null,
        string? purpose = null,
        string? search = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ServiceListResponse>(
            Endpoint("/api/v1/services", new
            {
                serverId,
                includeRetired,
                status = string.IsNullOrWhiteSpace(status) ? null : status.Trim(),
                purpose = string.IsNullOrWhiteSpace(purpose) ? null : purpose.Trim(),
                search = string.IsNullOrWhiteSpace(search) ? null : search.Trim()
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ServiceDetailResponse> GetServiceAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Get<ServiceDetailResponse>(
            Endpoint($"/api/v1/services/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<InfrastructureDataQualityResponse> ScanInfrastructureDataQualityAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<InfrastructureDataQualityResponse>(
            Endpoint("/api/v1/services/data-quality"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ServiceDetailResponse> CreateServiceAsync(
        CreateServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<ServiceDetailResponse>(
            Endpoint("/api/v1/services"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ServiceDetailResponse> UpdateServiceAsync(
        int id,
        UpdateServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<ServiceDetailResponse>(
            Endpoint($"/api/v1/services/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ServiceDetailResponse> RetireServiceAsync(
        int id,
        string? concurrencyToken = null,
        CancellationToken cancellationToken = default) =>
        await http.Post<ServiceDetailResponse>(
            Endpoint($"/api/v1/services/{id}/retire"),
            new AiurApiPayload(new RetireResourceRequest { ConcurrencyToken = concurrencyToken }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<DnsProviderListResponse> ListDnsProvidersAsync(CancellationToken cancellationToken = default) =>
        await http.Get<DnsProviderListResponse>(
            Endpoint("/api/v1/services/dns-providers"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<DnsProviderResponse> CreateDnsProviderAsync(
        CreateDnsProviderRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<DnsProviderResponse>(
            Endpoint("/api/v1/services/dns-providers"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteDnsProviderAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/services/dns-providers/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Domain Aliases ----

    public async Task<DomainAliasListResponse> ListDomainAliasesAsync(CancellationToken cancellationToken = default) =>
        await http.Get<DomainAliasListResponse>(
            Endpoint("/api/v1/domain-aliases"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<DomainAliasDetailResponse> GetDomainAliasAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Get<DomainAliasDetailResponse>(
            Endpoint($"/api/v1/domain-aliases/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<DomainAliasDetailResponse> CreateDomainAliasAsync(
        CreateDomainAliasRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<DomainAliasDetailResponse>(
            Endpoint("/api/v1/domain-aliases"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<DomainAliasDetailResponse> UpdateDomainAliasAsync(
        int id,
        UpdateDomainAliasRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<DomainAliasDetailResponse>(
            Endpoint($"/api/v1/domain-aliases/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteDomainAliasAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/domain-aliases/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Service / DNS Audit ----

    public async Task<ServiceAuditStatusResponse> GetServiceAuditStatusAsync(
        int historyCount = 20,
        CancellationToken cancellationToken = default) =>
        await http.Get<ServiceAuditStatusResponse>(
            Endpoint("/api/v1/service-audit", new { historyCount }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ServiceAuditSettingsResponse> GetServiceAuditSettingsAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<ServiceAuditSettingsResponse>(
            Endpoint("/api/v1/service-audit/settings"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ServiceAuditSettingsResponse> UpdateServiceAuditSettingsAsync(
        UpdateServiceAuditSettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<ServiceAuditSettingsResponse>(
            Endpoint("/api/v1/service-audit/settings"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<TriggerServiceAuditResponse> RefreshServiceAuditAsync(
        CancellationToken cancellationToken = default) =>
        await http.Post<TriggerServiceAuditResponse>(
            Endpoint("/api/v1/service-audit/refresh"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- SSH Keys ----

    public async Task<SshKeyListResponse> ListSshKeysAsync(
        string? userId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<SshKeyListResponse>(
            Endpoint("/api/v1/ssh-keys", new { userId = string.IsNullOrWhiteSpace(userId) ? null : userId.Trim() }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<SshKeyDetailResponse> GetSshKeyAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Get<SshKeyDetailResponse>(
            Endpoint($"/api/v1/ssh-keys/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<SshKeyDetailResponse> CreateSshKeyAsync(
        CreateSshKeyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<SshKeyDetailResponse>(
            Endpoint("/api/v1/ssh-keys"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<SshKeyDetailResponse> UpdateSshKeyAsync(
        int id,
        UpdateSshKeyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<SshKeyDetailResponse>(
            Endpoint($"/api/v1/ssh-keys/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteSshKeyAsync(int id, CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/ssh-keys/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Passwords ----

    public async Task<PasswordListResponse> ListPasswordsAsync(
        bool all = false,
        CancellationToken cancellationToken = default) =>
        await http.Get<PasswordListResponse>(
            Endpoint("/api/v1/passwords", new { all }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<PasswordDetailResponse> GetPasswordAsync(Guid id, CancellationToken cancellationToken = default) =>
        await http.Get<PasswordDetailResponse>(
            Endpoint($"/api/v1/passwords/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<PasswordDetailResponse> CreatePasswordAsync(
        CreatePasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<PasswordDetailResponse>(
            Endpoint("/api/v1/passwords"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<PasswordDetailResponse> UpdatePasswordAsync(
        Guid id,
        UpdatePasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<PasswordDetailResponse>(
            Endpoint($"/api/v1/passwords/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeletePasswordAsync(Guid id, CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/passwords/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<PasswordShareListResponse> ListPasswordSharesAsync(
        Guid passwordId,
        CancellationToken cancellationToken = default) =>
        await http.Get<PasswordShareListResponse>(
            Endpoint($"/api/v1/passwords/{passwordId}/shares"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<PasswordShareDetailResponse> AddPasswordShareAsync(
        Guid passwordId,
        AddPasswordShareRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<PasswordShareDetailResponse>(
            Endpoint($"/api/v1/passwords/{passwordId}/shares"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> RemovePasswordShareAsync(
        Guid passwordId,
        Guid shareId,
        CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/passwords/{passwordId}/shares/{shareId}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
}
