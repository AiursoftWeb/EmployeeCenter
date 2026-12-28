using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Aiursoft.AiurProtocol;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Services;
using Aiursoft.EmployeeCenter.SDK.Models;
using Microsoft.Extensions.Options;

namespace Aiursoft.EmployeeCenter.SDK;

public sealed partial class EmployeeCenterApiClient(
    AiurProtocolClient http,
    IHttpClientFactory clientFactory,
    IOptions<EmployeeCenterApiOptions> options,
    IEmployeeCenterAccessTokenProvider tokenProvider) : IDisposable
{
    private readonly string _endpoint = options.Value.Endpoint.TrimEnd('/');
    private readonly HttpClient _rawHttp = clientFactory.CreateClient();

    public async Task<WhoAmIResponse> WhoAmIAsync(CancellationToken cancellationToken = default) =>
        await http.Get<WhoAmIResponse>(
            Endpoint("/api/v1/whoami"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Files ----

    public async Task<FileUploadGrantResponse> RequestUploadGrantAsync(
        string purpose,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        return await http.Post<FileUploadGrantResponse>(
            Endpoint("/api/v1/files/upload-grant"),
            new AiurApiPayload(new FileUploadGrantRequest { Purpose = purpose.Trim() }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<UploadedFileResult> UploadFileAsync(
        string purpose,
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var grant = await RequestUploadGrantAsync(purpose, cancellationToken);
        if (string.IsNullOrWhiteSpace(grant.UploadUrl))
        {
            throw new InvalidDataException("The server returned an empty upload URL.");
        }

        using var multipart = new MultipartFormDataContent();
        var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        multipart.Add(streamContent, "file", Path.GetFileName(fileName));

        var uploadUri = ResolveSameOriginUri(grant.UploadUrl);
        using var request = new HttpRequestMessage(HttpMethod.Post, uploadUri);
        request.Content = multipart;
        var token = await tokenProvider.GetAccessTokenAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await _rawHttp.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.IsNullOrWhiteSpace(responseBody)
                    ? $"File upload failed with HTTP {(int)response.StatusCode}."
                    : $"File upload failed with HTTP {(int)response.StatusCode}: {responseBody.Trim()}",
                inner: null,
                response.StatusCode);
        }

        var result = JsonSerializer.Deserialize<UploadedFileResult>(
            responseBody,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (result == null || string.IsNullOrWhiteSpace(result.Path))
        {
            throw new InvalidDataException("The server returned an invalid upload response.");
        }

        return result;
    }

    public async Task<long> DownloadFileAsync(
        string urlOrPath,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(urlOrPath);
        ArgumentNullException.ThrowIfNull(destination);

        var downloadUri = ResolveSameOriginUri(urlOrPath);
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
        var token = await tokenProvider.GetAccessTokenAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await _rawHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"File download failed with HTTP {(int)response.StatusCode} ({response.StatusCode}).",
                inner: null,
                response.StatusCode);
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[81920];
        long totalBytes = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            totalBytes += read;
        }

        return totalBytes;
    }

    // ---- Company Entities & Invoice Draft ----

    public async Task<ListCompanyEntitiesResponse> ListCompanyEntitiesAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<ListCompanyEntitiesResponse>(
            Endpoint("/api/v1/company-entities"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CompanyEntityResponse> GetCompanyEntityAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<CompanyEntityResponse>(
            Endpoint($"/api/v1/company-entities/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CompanyEntityResponse> CreateCompanyEntityAsync(
        SaveCompanyEntityRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<CompanyEntityResponse>(
            Endpoint("/api/v1/company-entities"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<CompanyEntityResponse> UpdateCompanyEntityAsync(
        int id,
        SaveCompanyEntityRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<CompanyEntityResponse>(
            Endpoint($"/api/v1/company-entities/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteCompanyEntityAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/company-entities/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<CompanyEntityLogsResponse> GetCompanyEntityLogsAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<CompanyEntityLogsResponse>(
            Endpoint($"/api/v1/company-entities/{id}/logs"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<InvoiceDraftResponse> GetInvoiceDraftAsync(
        int sellerId,
        int? buyerId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<InvoiceDraftResponse>(
            Endpoint("/api/v1/company-entities/invoice-draft", new { sellerId, buyerId }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Ledger ----

    public async Task<ListLedgerEntitiesResponse> ListLedgerEntitiesAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<ListLedgerEntitiesResponse>(
            Endpoint("/api/v1/ledger/entities"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ListLedgerAccountsResponse> ListLedgerAccountsAsync(
        int entityId,
        bool includeArchived = true,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListLedgerAccountsResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/accounts", new { includeArchived }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerAccountResponse> CreateLedgerAccountAsync(
        int entityId,
        SaveLedgerAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<LedgerAccountResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/accounts"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<LedgerAccountResponse> UpdateLedgerAccountAsync(
        int accountId,
        SaveLedgerAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<LedgerAccountResponse>(
            Endpoint($"/api/v1/ledger/accounts/{accountId}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ListLedgerTransactionsResponse> ListLedgerTransactionsAsync(
        int entityId,
        int? accountId = null,
        int? year = null,
        int? month = null,
        int take = 100,
        int skip = 0,
        string? search = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        bool missingAttachments = false,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListLedgerTransactionsResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/transactions", new
            {
                accountId,
                year,
                month,
                fromDate = fromDate?.ToString("O", CultureInfo.InvariantCulture),
                toDate = toDate?.ToString("O", CultureInfo.InvariantCulture),
                take,
                skip,
                search,
                missingAttachments = missingAttachments ? (bool?)true : null
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ExportLedgerTransactionsResponse> ExportLedgerTransactionsAsync(
        int entityId,
        int? accountId = null,
        int? year = null,
        int? month = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        string? search = null,
        bool missingAttachments = false,
        CancellationToken cancellationToken = default) =>
        await http.Get<ExportLedgerTransactionsResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/export/transactions", new
            {
                accountId,
                year,
                month,
                fromDate = fromDate?.ToString("O", CultureInfo.InvariantCulture),
                toDate = toDate?.ToString("O", CultureInfo.InvariantCulture),
                search,
                missingAttachments = missingAttachments ? (bool?)true : null
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerTransactionResponse> GetLedgerTransactionAsync(
        int transactionId,
        CancellationToken cancellationToken = default) =>
        await http.Get<LedgerTransactionResponse>(
            Endpoint($"/api/v1/ledger/transactions/{transactionId}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerTransactionResponse> CreateLedgerTransactionAsync(
        int entityId,
        SaveLedgerTransactionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<LedgerTransactionResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/transactions"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<LedgerTransactionResponse> UpdateLedgerTransactionAsync(
        int transactionId,
        SaveLedgerTransactionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<LedgerTransactionResponse>(
            Endpoint($"/api/v1/ledger/transactions/{transactionId}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteLedgerTransactionAsync(
        int transactionId,
        CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/ledger/transactions/{transactionId}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<TransactionOcrResultsResponse> GetLedgerTransactionOcrAsync(
        int transactionId,
        CancellationToken cancellationToken = default) =>
        await http.Get<TransactionOcrResultsResponse>(
            Endpoint($"/api/v1/ledger/transactions/{transactionId}/ocr"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerSummaryResponse> GetLedgerSummaryAsync(
        int entityId,
        int? accountId = null,
        int? year = null,
        int? month = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        string? fx = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<LedgerSummaryResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/summary", new
            {
                accountId,
                year,
                month,
                fromDate = fromDate?.ToString("O", CultureInfo.InvariantCulture),
                toDate = toDate?.ToString("O", CultureInfo.InvariantCulture),
                fx
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerTrialBalanceResponse> GetLedgerTrialBalanceAsync(
        int entityId,
        int? year = null,
        int? month = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        string? fx = null,
        bool includeArchived = true,
        CancellationToken cancellationToken = default) =>
        await http.Get<LedgerTrialBalanceResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/trial-balance", new
            {
                year,
                month,
                fromDate = fromDate?.ToString("O", CultureInfo.InvariantCulture),
                toDate = toDate?.ToString("O", CultureInfo.InvariantCulture),
                fx,
                includeArchived
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerChartResponse> GetLedgerChartAsync(
        int entityId,
        int? accountId = null,
        int? year = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<LedgerChartResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/chart", new { accountId, year }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerAssetTrendResponse> GetLedgerAssetTrendAsync(
        int entityId,
        int? accountId = null,
        int? year = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<LedgerAssetTrendResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/asset-trend", new { accountId, year }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LedgerDistributionResponse> GetLedgerDistributionAsync(
        int entityId,
        int accountId,
        int? year = null,
        int? month = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<LedgerDistributionResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/distribution", new { accountId, year, month }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Payrolls ----

    public async Task<ListPayrollsResponse> ListMyPayrollsAsync(
        int? year = null,
        int? month = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListPayrollsResponse>(
            Endpoint("/api/v1/payrolls/mine", new { year, month }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ListPayrollsResponse> ListPayrollsAsync(
        string? userId = null,
        int? year = null,
        int? month = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListPayrollsResponse>(
            Endpoint("/api/v1/payrolls", new { userId, year, month }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<PayrollResponse> GetPayrollAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<PayrollResponse>(
            Endpoint($"/api/v1/payrolls/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<PayrollResponse> CreatePayrollAsync(
        SavePayrollRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<PayrollResponse>(
            Endpoint("/api/v1/payrolls"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<PayrollResponse> UpdatePayrollAsync(
        int id,
        SavePayrollRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<PayrollResponse>(
            Endpoint($"/api/v1/payrolls/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<string> ExportPayrollsCsvAsync(
        string? userId = null,
        int? year = null,
        CancellationToken cancellationToken = default)
    {
        var queryParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(userId))
        {
            queryParts.Add($"userId={Uri.EscapeDataString(userId.Trim())}");
        }

        if (year.HasValue)
        {
            queryParts.Add($"year={year.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        var path = queryParts.Count > 0
            ? $"/api/v1/payrolls/export?{string.Join("&", queryParts)}"
            : "/api/v1/payrolls/export";
        var exportUri = ResolveSameOriginUri(path);
        using var request = new HttpRequestMessage(HttpMethod.Get, exportUri);
        var token = await tokenProvider.GetAccessTokenAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await _rawHttp.SendAsync(request, cancellationToken);
        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.IsNullOrWhiteSpace(content)
                    ? $"Payroll export failed with HTTP {(int)response.StatusCode} ({response.StatusCode})."
                    : $"Payroll export failed with HTTP {(int)response.StatusCode}: {content.Trim()}",
                inner: null,
                response.StatusCode);
        }

        return content;
    }

    // ---- Reimbursements ----

    public async Task<ListReimbursementsResponse> ListMyReimbursementsAsync(
        string? status = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListReimbursementsResponse>(
            Endpoint("/api/v1/reimbursements/mine", new { status }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ManageReimbursementsResponse> ManageReimbursementsAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<ManageReimbursementsResponse>(
            Endpoint("/api/v1/reimbursements/manage"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ReimbursementResponse> GetReimbursementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<ReimbursementResponse>(
            Endpoint($"/api/v1/reimbursements/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ReimbursementResponse> CreateReimbursementAsync(
        SaveReimbursementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<ReimbursementResponse>(
            Endpoint("/api/v1/reimbursements"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ReimbursementResponse> UpdateReimbursementAsync(
        int id,
        SaveReimbursementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<ReimbursementResponse>(
            Endpoint($"/api/v1/reimbursements/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteReimbursementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/reimbursements/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ReimbursementResponse> RevokeReimbursementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<ReimbursementResponse>(
            Endpoint($"/api/v1/reimbursements/{id}/revoke"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ReimbursementResponse> AcknowledgeReimbursementAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<ReimbursementResponse>(
            Endpoint($"/api/v1/reimbursements/{id}/acknowledge"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ReimbursementResponse> ReimburseAsync(
        int id,
        string comment,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(comment);
        return await http.Post<ReimbursementResponse>(
            Endpoint($"/api/v1/reimbursements/{id}/reimburse"),
            new AiurApiPayload(new ReviewReimbursementRequest { Comment = comment.Trim() }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ReimbursementResponse> RejectReimbursementAsync(
        int id,
        string comment,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(comment);
        return await http.Post<ReimbursementResponse>(
            Endpoint($"/api/v1/reimbursements/{id}/reject"),
            new AiurApiPayload(new ReviewReimbursementRequest { Comment = comment.Trim() }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Users, Reporting Line & Promotions ----

    public async Task<SearchUsersResponse> SearchUsersAsync(
        string? query = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        await http.Get<SearchUsersResponse>(
            Endpoint("/api/v1/users/search", new { query, page, pageSize }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ListUsersResponse> ListUsersAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<ListUsersResponse>(
            Endpoint("/api/v1/users"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<UserDetailResponse> GetUserAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return await http.Get<UserDetailResponse>(
            Endpoint($"/api/v1/users/{Uri.EscapeDataString(id.Trim())}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<UserDetailResponse> CreateUserAsync(
        CreateUserRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<UserDetailResponse>(
            Endpoint("/api/v1/users"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<UserDetailResponse> UpdateUserAsync(
        string id,
        UpdateUserRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<UserDetailResponse>(
            Endpoint($"/api/v1/users/{Uri.EscapeDataString(id.Trim())}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<UserDetailResponse> UpdateUserRolesAsync(
        string id,
        IEnumerable<string> roles,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(roles);
        return await http.Put<UserDetailResponse>(
            Endpoint($"/api/v1/users/{Uri.EscapeDataString(id.Trim())}/roles"),
            new AiurApiPayload(new UpdateUserRolesRequest { Roles = roles.ToList() }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteUserAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return await http.Http<AiurResponse>(
            Endpoint($"/api/v1/users/{Uri.EscapeDataString(id.Trim())}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<UserDetailResponse> UpdateMyProfileAsync(
        UpdateMyProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<UserDetailResponse>(
            Endpoint("/api/v1/users/me/profile"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ReportLineResponse> GetReportLineAsync(
        string? userId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ReportLineResponse>(
            Endpoint("/api/v1/users/report-line", new { userId }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ListPromotionsResponse> ListPromotionsAsync(
        int take = 100,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListPromotionsResponse>(
            Endpoint("/api/v1/users/promotions", new { take }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<PromotionResponse> CreatePromotionAsync(
        CreatePromotionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<PromotionResponse>(
            Endpoint("/api/v1/users/promotions"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    // ---- Roles & Permissions ----

    public async Task<ListRolesResponse> ListRolesAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<ListRolesResponse>(
            Endpoint("/api/v1/roles"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<RoleResponse> GetRoleAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return await http.Get<RoleResponse>(
            Endpoint($"/api/v1/roles/{Uri.EscapeDataString(id.Trim())}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<RoleResponse> CreateRoleAsync(
        SaveRoleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<RoleResponse>(
            Endpoint("/api/v1/roles"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<RoleResponse> UpdateRoleAsync(
        string id,
        SaveRoleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<RoleResponse>(
            Endpoint($"/api/v1/roles/{Uri.EscapeDataString(id.Trim())}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteRoleAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return await http.Http<AiurResponse>(
            Endpoint($"/api/v1/roles/{Uri.EscapeDataString(id.Trim())}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ListPermissionsResponse> ListPermissionsAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<ListPermissionsResponse>(
            Endpoint("/api/v1/roles/permissions"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Leaves ----

    public async Task<MyLeavesResponse> GetMyLeavesAsync(
        int? year = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<MyLeavesResponse>(
            Endpoint("/api/v1/leaves/mine", new { year }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LeaveApplicationResponse> ApplyLeaveAsync(
        ApplyLeaveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<LeaveApplicationResponse>(
            Endpoint("/api/v1/leaves"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<LeaveApplicationResponse> WithdrawLeaveAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<LeaveApplicationResponse>(
            Endpoint($"/api/v1/leaves/{id}/withdraw"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<IncomingLeavesResponse> GetIncomingLeavesAsync(
        bool showAll = true,
        CancellationToken cancellationToken = default) =>
        await http.Get<IncomingLeavesResponse>(
            Endpoint("/api/v1/leaves/incoming", new { showAll }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<LeaveApplicationResponse> ReviewLeaveAsync(
        int id,
        bool approved,
        CancellationToken cancellationToken = default) =>
        await http.Post<LeaveApplicationResponse>(
            Endpoint($"/api/v1/leaves/{id}/review"),
            new AiurApiPayload(new ReviewLeaveRequest { Approved = approved }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<TeamCalendarResponse> GetTeamCalendarAsync(
        string? searchUserId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<TeamCalendarResponse>(
            Endpoint("/api/v1/leaves/team-calendar", new { searchUserId }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<HolidaysResponse> GetHolidaysAsync(
        DateTime? start = null,
        DateTime? end = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<HolidaysResponse>(
            Endpoint("/api/v1/leaves/holidays", new
            {
                start = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                end = end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Contracts & Folders ----

    public async Task<ListContractsResponse> ListContractsAsync(
        int? folderId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListContractsResponse>(
            Endpoint("/api/v1/contracts", new { folderId }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ContractResponse> GetContractAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<ContractResponse>(
            Endpoint($"/api/v1/contracts/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ContractResponse> CreateContractAsync(
        SaveContractRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<ContractResponse>(
            Endpoint("/api/v1/contracts"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ContractResponse> UpdateContractAsync(
        int id,
        SaveContractRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<ContractResponse>(
            Endpoint($"/api/v1/contracts/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ContractResponse> MoveContractAsync(
        int id,
        int? folderId,
        CancellationToken cancellationToken = default) =>
        await http.Post<ContractResponse>(
            Endpoint($"/api/v1/contracts/{id}/move"),
            new AiurApiPayload(new MoveContractRequest { FolderId = folderId }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AiurResponse> DeleteContractAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/contracts/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ContractOcrResponse> GetContractOcrAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<ContractOcrResponse>(
            Endpoint($"/api/v1/contracts/{id}/ocr"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ContractOcrResponse> ResetContractOcrAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Post<ContractOcrResponse>(
            Endpoint($"/api/v1/contracts/{id}/reset-ocr"),
            new AiurApiPayload(new { }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ContractHistoryResponse> GetContractHistoryAsync(
        string? contractKey = null,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default) =>
        await http.Get<ContractHistoryResponse>(
            Endpoint("/api/v1/contracts/history", new { contractKey, page, pageSize }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ListContractFoldersResponse> ListContractFoldersAsync(
        int? parentFolderId = null,
        bool all = false,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListContractFoldersResponse>(
            Endpoint("/api/v1/contracts/folders", new { parentFolderId, all }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<ContractFolderResponse> CreateContractFolderAsync(
        SaveContractFolderRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<ContractFolderResponse>(
            Endpoint("/api/v1/contracts/folders"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<ContractFolderResponse> UpdateContractFolderAsync(
        int id,
        SaveContractFolderRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<ContractFolderResponse>(
            Endpoint($"/api/v1/contracts/folders/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteContractFolderAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/contracts/folders/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    // ---- Weekly Reports & Notepad ----

    public async Task<ListWeeklyReportsResponse> ListWeeklyReportsAsync(
        string? userId = null,
        int take = 20,
        DateTime? beforeWeek = null,
        DateTime? beforeCreate = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<ListWeeklyReportsResponse>(
            Endpoint("/api/v1/weekly-reports", new
            {
                userId,
                take,
                beforeWeek = beforeWeek?.ToString("O", CultureInfo.InvariantCulture),
                beforeCreate = beforeCreate?.ToString("O", CultureInfo.InvariantCulture)
            }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<WeeklyReportResponse> GetWeeklyReportAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Get<WeeklyReportResponse>(
            Endpoint($"/api/v1/weekly-reports/{id}"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<AvailableWeeksResponse> GetAvailableWeeklyReportWeeksAsync(
        string? userId = null,
        CancellationToken cancellationToken = default) =>
        await http.Get<AvailableWeeksResponse>(
            Endpoint("/api/v1/weekly-reports/available-weeks", new { userId }),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<WeeklyReportResponse> CreateWeeklyReportAsync(
        CreateWeeklyReportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Post<WeeklyReportResponse>(
            Endpoint("/api/v1/weekly-reports"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<WeeklyReportResponse> UpdateWeeklyReportAsync(
        int id,
        UpdateWeeklyReportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await http.Put<WeeklyReportResponse>(
            Endpoint($"/api/v1/weekly-reports/{id}"),
            new AiurApiPayload(request),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));
    }

    public async Task<AiurResponse> DeleteWeeklyReportAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        await http.Http<AiurResponse>(
            Endpoint($"/api/v1/weekly-reports/{id}"),
            new AiurApiPayload(new { }),
            HttpMethod.Delete,
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<NotepadResponse> GetNotepadAsync(
        CancellationToken cancellationToken = default) =>
        await http.Get<NotepadResponse>(
            Endpoint("/api/v1/weekly-reports/notepad"),
            headers: await AuthorizationHeadersAsync(cancellationToken));

    public async Task<NotepadResponse> SaveNotepadAsync(
        string content,
        CancellationToken cancellationToken = default) =>
        await http.Put<NotepadResponse>(
            Endpoint("/api/v1/weekly-reports/notepad"),
            new AiurApiPayload(new SaveNotepadRequest { Content = content }),
            BodyFormat.HttpJsonBody,
            headers: await AuthorizationHeadersAsync(cancellationToken));

    private AiurApiEndpoint Endpoint(string route) => new(_endpoint, route, new { });

    private AiurApiEndpoint Endpoint(string route, object parameters) => new(_endpoint, route, parameters);

    private Uri ResolveSameOriginUri(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Protocol-relative URLs are not allowed.");
        }

        var baseUri = new Uri($"{_endpoint}/");
        // Note: on Unix, Uri.TryCreate("/path", UriKind.Absolute, ...) succeeds as a file:// URI.
        // Treat leading '/' as a server-relative path and only parse absolute URIs when a scheme is present.
        if (!trimmed.StartsWith('/') && Uri.TryCreate(trimmed, UriKind.Absolute, out var absoluteUri))
        {
            if (absoluteUri.Scheme is not ("http" or "https"))
            {
                throw new InvalidDataException("Only HTTP and HTTPS URLs are supported.");
            }

            if (!string.Equals(absoluteUri.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(absoluteUri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                absoluteUri.Port != baseUri.Port)
            {
                throw new InvalidDataException("Cross-origin file URLs are not allowed.");
            }

            return absoluteUri;
        }

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Only HTTP and HTTPS URLs are supported.");
        }

        return new Uri(baseUri, trimmed);
    }

    private async Task<IDictionary<string, string>> AuthorizationHeadersAsync(CancellationToken cancellationToken)
    {
        var token = await tokenProvider.GetAccessTokenAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new Dictionary<string, string>();
        }

        return new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {token}"
        };
    }

    public void Dispose() => _rawHttp.Dispose();
}
