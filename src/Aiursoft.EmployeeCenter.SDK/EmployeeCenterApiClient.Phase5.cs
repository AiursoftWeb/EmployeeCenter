using Aiursoft.AiurProtocol;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.SDK;

public sealed partial class EmployeeCenterApiClient
{
    private async Task<AiurResponse> DeleteEndpointAsync(string route, CancellationToken cancellationToken) =>
        await http.Http<AiurResponse>(
            Endpoint(route),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Collection Channels & Records ----

    public async Task<CollectionChannelListResponse> ListCollectionChannelsAsync(
        string? status = null,
        int? payerId = null,
        int? payeeId = null,
        int? contractId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<CollectionChannelListResponse>(
            Endpoint("/api/v1/collection-channels", new
            {
                status = string.IsNullOrWhiteSpace(status) ? null : status.Trim(),
                payerId,
                payeeId,
                contractId
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CollectionChannelDetailResponse> GetCollectionChannelAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<CollectionChannelDetailResponse>(
            Endpoint($"/api/v1/collection-channels/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CollectionChannelDetailResponse> CreateCollectionChannelAsync(
        CreateCollectionChannelRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<CollectionChannelDetailResponse>(
            Endpoint("/api/v1/collection-channels"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<CollectionChannelDetailResponse> UpdateCollectionChannelAsync(
        int id,
        UpdateCollectionChannelRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<CollectionChannelDetailResponse>(
            Endpoint($"/api/v1/collection-channels/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<CollectionChannelDetailResponse> TerminateCollectionChannelAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<CollectionChannelDetailResponse>(
            Endpoint($"/api/v1/collection-channels/{id}/terminate"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CollectionRecordDetailResponse> CreateCollectionRecordAsync(
        int channelId,
        CreateCollectionRecordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<CollectionRecordDetailResponse>(
            Endpoint($"/api/v1/collection-channels/{channelId}/records"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<CollectionRecordDetailResponse> UpdateCollectionRecordAsync(
        int recordId,
        UpdateCollectionRecordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<CollectionRecordDetailResponse>(
            Endpoint($"/api/v1/collection-channels/records/{recordId}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteCollectionRecordAsync(
        int recordId,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/collection-channels/records/{recordId}", cancellationToken);

    // ---- CRM / Customer Relationships ----

    public async Task<CustomerListResponse> ListCustomersAsync(
        int? companyEntityId = null,
        string? search = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<CustomerListResponse>(
            Endpoint("/api/v1/customers", new
            {
                companyEntityId,
                search = string.IsNullOrWhiteSpace(search) ? null : search.Trim()
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CustomerDetailResponse> GetCustomerAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<CustomerDetailResponse>(
            Endpoint($"/api/v1/customers/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CustomerDetailResponse> CreateCustomerAsync(
        SaveCustomerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<CustomerDetailResponse>(
            Endpoint("/api/v1/customers"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<CustomerDetailResponse> UpdateCustomerAsync(
        int id,
        SaveCustomerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<CustomerDetailResponse>(
            Endpoint($"/api/v1/customers/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteCustomerAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/customers/{id}", cancellationToken);

    // ---- Market Channels ----

    public async Task<MarketChannelListResponse> ListMarketChannelsAsync(
        string? managerId = null,
        string? search = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<MarketChannelListResponse>(
            Endpoint("/api/v1/market-channels", new
            {
                managerId = string.IsNullOrWhiteSpace(managerId) ? null : managerId.Trim(),
                search = string.IsNullOrWhiteSpace(search) ? null : search.Trim()
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<MarketChannelDetailResponse> GetMarketChannelAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<MarketChannelDetailResponse>(
            Endpoint($"/api/v1/market-channels/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<MarketChannelDetailResponse> CreateMarketChannelAsync(
        SaveMarketChannelRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<MarketChannelDetailResponse>(
            Endpoint("/api/v1/market-channels"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<MarketChannelDetailResponse> UpdateMarketChannelAsync(
        int id,
        SaveMarketChannelRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<MarketChannelDetailResponse>(
            Endpoint($"/api/v1/market-channels/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteMarketChannelAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/market-channels/{id}", cancellationToken);

    // ---- Blueprints & Folders ----

    public async Task<BlueprintListResponse> ListBlueprintsAsync(
        int? folderId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<BlueprintListResponse>(
            Endpoint("/api/v1/blueprints", new { folderId }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<BlueprintDetailResponse> GetBlueprintAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<BlueprintDetailResponse>(
            Endpoint($"/api/v1/blueprints/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<BlueprintDetailResponse> CreateBlueprintAsync(
        SaveBlueprintRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<BlueprintDetailResponse>(
            Endpoint("/api/v1/blueprints"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<BlueprintDetailResponse> UpdateBlueprintAsync(
        int id,
        SaveBlueprintRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<BlueprintDetailResponse>(
            Endpoint($"/api/v1/blueprints/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteBlueprintAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/blueprints/{id}", cancellationToken);

    public async Task<BlueprintFolderListResponse> ListBlueprintFoldersAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<BlueprintFolderListResponse>(
            Endpoint("/api/v1/blueprints/folders"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<BlueprintFolderDetailResponse> CreateBlueprintFolderAsync(
        SaveBlueprintFolderRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<BlueprintFolderDetailResponse>(
            Endpoint("/api/v1/blueprints/folders"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<BlueprintFolderDetailResponse> UpdateBlueprintFolderAsync(
        int id,
        SaveBlueprintFolderRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<BlueprintFolderDetailResponse>(
            Endpoint($"/api/v1/blueprints/folders/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteBlueprintFolderAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/blueprints/folders/{id}", cancellationToken);

    // ---- Project Requirements ----

    public async Task<RequirementListResponse> ListRequirementsAsync(
        string scope = "approved",
        CancellationToken cancellationToken = default) =>
        await http.Get<RequirementListResponse>(
            Endpoint("/api/v1/requirements", new { scope = string.IsNullOrWhiteSpace(scope) ? "approved" : scope.Trim() }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<RequirementDetailResponse> GetRequirementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<RequirementDetailResponse>(
            Endpoint($"/api/v1/requirements/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<RequirementDetailResponse> CreateRequirementAsync(
        SaveRequirementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<RequirementDetailResponse>(
            Endpoint("/api/v1/requirements"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<RequirementDetailResponse> UpdateRequirementAsync(
        int id,
        SaveRequirementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<RequirementDetailResponse>(
            Endpoint($"/api/v1/requirements/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<RequirementDetailResponse> ApproveRequirementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<RequirementDetailResponse>(
            Endpoint($"/api/v1/requirements/{id}/approve"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<RequirementDetailResponse> RejectRequirementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<RequirementDetailResponse>(
            Endpoint($"/api/v1/requirements/{id}/reject"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<RequirementDetailResponse> RequestChangesRequirementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<RequirementDetailResponse>(
            Endpoint($"/api/v1/requirements/{id}/request-changes"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<RequirementCommentResponse> AddRequirementCommentAsync(
        int id,
        AddRequirementCommentRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<RequirementCommentResponse>(
            Endpoint($"/api/v1/requirements/{id}/comments"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Qualifications ----

    public async Task<QualificationListResponse> ListQualificationsAsync(
        bool includeRetired = false,
        CancellationToken cancellationToken = default) =>
        await http.Get<QualificationListResponse>(
            Endpoint("/api/v1/qualifications", new { includeRetired }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<QualificationDetailResponse> CreateQualificationAsync(
        CreateQualificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<QualificationDetailResponse>(
            Endpoint("/api/v1/qualifications"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<QualificationDetailResponse> RetireQualificationAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<QualificationDetailResponse>(
            Endpoint($"/api/v1/qualifications/{id}/retire"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<QualificationDetailResponse> EnableQualificationAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<QualificationDetailResponse>(
            Endpoint($"/api/v1/qualifications/{id}/enable"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<QualificationDownloadDetailResponse> ApplyQualificationAsync(
        ApplyQualificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<QualificationDownloadDetailResponse>(
            Endpoint("/api/v1/qualifications/apply"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<QualificationDownloadListResponse> ListQualificationRecordsAsync(
        bool all = false,
        string? query = null,
        int page = 1,
        CancellationToken cancellationToken = default) =>
        await http.Get<QualificationDownloadListResponse>(
            Endpoint("/api/v1/qualifications/records", new
            {
                all,
                query = string.IsNullOrWhiteSpace(query) ? null : query.Trim(),
                page = Math.Max(1, page)
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<QualificationDownloadDetailResponse> GetQualificationRecordAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        await http.Get<QualificationDownloadDetailResponse>(
            Endpoint($"/api/v1/qualifications/records/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<QualificationDownloadLinkResponse> IssueQualificationDownloadLinkAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        await http.Post<QualificationDownloadLinkResponse>(
            Endpoint($"/api/v1/qualifications/records/{id}/download-link"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<QualificationDetectResponse> DetectQualificationLeakAsync(
        DetectQualificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<QualificationDetectResponse>(
            Endpoint("/api/v1/qualifications/detect"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Onboarding ----

    public async Task<MyOnboardingResponse> GetMyOnboardingAsync(CancellationToken cancellationToken = default) =>
        await http.Get<MyOnboardingResponse>(
            Endpoint("/api/v1/onboarding/mine"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<OnboardingTaskActionResponse> StartOnboardingTaskAsync(
        int taskId,
        CancellationToken cancellationToken = default) =>
        await http.Post<OnboardingTaskActionResponse>(
            Endpoint($"/api/v1/onboarding/start/{taskId}"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<OnboardingTaskActionResponse> CompleteOnboardingTaskAsync(
        int taskId,
        CancellationToken cancellationToken = default) =>
        await http.Post<OnboardingTaskActionResponse>(
            Endpoint($"/api/v1/onboarding/complete/{taskId}"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<OnboardingAdminListResponse> ListOnboardingTasksAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<OnboardingAdminListResponse>(
            Endpoint("/api/v1/onboarding/tasks"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<OnboardingTaskDetailResponse> CreateOnboardingTaskAsync(
        SaveOnboardingTaskRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<OnboardingTaskDetailResponse>(
            Endpoint("/api/v1/onboarding/tasks"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<OnboardingTaskDetailResponse> UpdateOnboardingTaskAsync(
        int id,
        SaveOnboardingTaskRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<OnboardingTaskDetailResponse>(
            Endpoint($"/api/v1/onboarding/tasks/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteOnboardingTaskAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/onboarding/tasks/{id}", cancellationToken);

    // ---- Certificates ----

    public async Task<CertificateCulturesResponse> ListCertificateCulturesAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<CertificateCulturesResponse>(
            Endpoint("/api/v1/certificates/cultures"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CertificateResponse> GenerateCertificateAsync(
        GenerateCertificateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<CertificateResponse>(
            Endpoint("/api/v1/certificates/generate"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Holiday Adjustments ----

    public async Task<HolidayAdjustmentListResponse> ListHolidayAdjustmentsAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<HolidayAdjustmentListResponse>(
            Endpoint("/api/v1/holiday-adjustments"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<HolidayCalendarResponse> GetHolidayCalendarAsync(
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default) =>
        await http.Get<HolidayCalendarResponse>(
            Endpoint("/api/v1/holiday-adjustments/calendar", new
            {
                start = start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                end = end.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ToggleHolidayDayResponse> ToggleHolidayDayAsync(
        DateTime date,
        CancellationToken cancellationToken = default) =>
        await http.Post<ToggleHolidayDayResponse>(
            Endpoint("/api/v1/holiday-adjustments/toggle"),
            new AiurApiPayload(new ToggleHolidayDayRequest { Date = date.Date }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<HolidayAdjustmentDetailResponse> CreateHolidayAdjustmentAsync(
        SaveHolidayAdjustmentRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<HolidayAdjustmentDetailResponse>(
            Endpoint("/api/v1/holiday-adjustments"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<HolidayAdjustmentDetailResponse> UpdateHolidayAdjustmentAsync(
        int id,
        SaveHolidayAdjustmentRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<HolidayAdjustmentDetailResponse>(
            Endpoint($"/api/v1/holiday-adjustments/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteHolidayAdjustmentAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/holiday-adjustments/{id}", cancellationToken);

    // ---- Audio & Meeting Minutes ----

    public async Task<AudioListResponse> ListAudiosAsync(
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        await http.Get<AudioListResponse>(
            Endpoint("/api/v1/audios", new
            {
                page = Math.Max(1, page),
                pageSize = Math.Clamp(pageSize, 1, 100)
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AudioDetailResponse> GetAudioAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<AudioDetailResponse>(
            Endpoint($"/api/v1/audios/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AudioDetailResponse> CreateAudioAsync(
        CreateAudioRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<AudioDetailResponse>(
            Endpoint("/api/v1/audios"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AudioDetailResponse> UpdateAudioAsync(
        int id,
        UpdateAudioRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<AudioDetailResponse>(
            Endpoint($"/api/v1/audios/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> DeleteAudioAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/audios/{id}", cancellationToken);

    public async Task<AudioDetailResponse> UpdateAudioTranscriptAsync(
        int id,
        UpdateAudioTranscriptRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<AudioDetailResponse>(
            Endpoint($"/api/v1/audios/{id}/transcript"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AudioDetailResponse> UpdateAudioMeetingMinutesAsync(
        int id,
        UpdateAudioMeetingMinutesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<AudioDetailResponse>(
            Endpoint($"/api/v1/audios/{id}/meeting-minutes"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AudioActionResponse> RegenerateAudioMeetingMinutesAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<AudioActionResponse>(
            Endpoint($"/api/v1/audios/{id}/regenerate-minutes"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AudioActionResponse> RetryAudioMediaAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<AudioActionResponse>(
            Endpoint($"/api/v1/audios/{id}/retry-media"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AudioActionResponse> ResetAudioAsrAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<AudioActionResponse>(
            Endpoint($"/api/v1/audios/{id}/reset-asr"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AudioShareListResponse> ListAudioSharesAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<AudioShareListResponse>(
            Endpoint($"/api/v1/audios/{id}/shares"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AudioShareDetailResponse> AddAudioShareAsync(
        int id,
        AddAudioShareRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<AudioShareDetailResponse>(
            Endpoint($"/api/v1/audios/{id}/shares"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public Task<AiurResponse> RemoveAudioShareAsync(
        int id,
        int shareId,
        CancellationToken cancellationToken = default) =>
        DeleteEndpointAsync($"/api/v1/audios/{id}/shares/{shareId}", cancellationToken);

    // ---- AI Assistant ----

    public async Task<AskAiResponse> AskAiAsync(
        AskAiRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<AskAiResponse>(
            Endpoint("/api/v1/ai/ask"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiTaskStatusResponse> GetAiTaskStatusAsync(
        string taskId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        return await http.Get<AiTaskStatusResponse>(
            Endpoint($"/api/v1/ai/tasks/{Uri.EscapeDataString(taskId.Trim())}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Global Settings ----

    public async Task<GlobalSettingListResponse> ListGlobalSettingsAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<GlobalSettingListResponse>(
            Endpoint("/api/v1/settings"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<GlobalSettingDetailResponse> GetGlobalSettingAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return await http.Get<GlobalSettingDetailResponse>(
            Endpoint($"/api/v1/settings/{Uri.EscapeDataString(key.Trim())}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<GlobalSettingDetailResponse> UpdateGlobalSettingAsync(
        string key,
        string value,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return await http.Put<GlobalSettingDetailResponse>(
            Endpoint($"/api/v1/settings/{Uri.EscapeDataString(key.Trim())}"),
            new AiurApiPayload(new UpdateGlobalSettingRequest { Value = value }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Background Jobs ----

    public async Task<BackgroundJobsResponse> ListBackgroundJobsAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<BackgroundJobsResponse>(
            Endpoint("/api/v1/jobs"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AiurResponse> TriggerBackgroundJobAsync(
        string jobTypeName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobTypeName);
        return await http.Post<AiurResponse>(
            Endpoint("/api/v1/jobs/trigger"),
            new AiurApiPayload(new TriggerJobRequest { JobTypeName = jobTypeName.Trim() }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> CancelBackgroundJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default) =>
        await http.Post<AiurResponse>(
            Endpoint($"/api/v1/jobs/{jobId}/cancel"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- System ----

    public async Task<SystemInfoResponse> GetSystemInfoAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<SystemInfoResponse>(
            Endpoint("/api/v1/system/info"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AiurResponse> ShutdownSystemAsync(
        CancellationToken cancellationToken = default) =>
        await http.Post<AiurResponse>(
            Endpoint("/api/v1/system/shutdown"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
}
