using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Aiursoft.AiurProtocol;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Services;
using Aiursoft.EmployeeCenter.SDK.Models;
using Microsoft.Extensions.Options;

namespace Aiursoft.EmployeeCenter.SDK;

public sealed class EmployeeCenterApiClient(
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
        CancellationToken cancellationToken = default) =>
        await http.Get<ListLedgerTransactionsResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/transactions", new { accountId, year, month, take }),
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
        CancellationToken cancellationToken = default) =>
        await http.Get<LedgerSummaryResponse>(
            Endpoint($"/api/v1/ledger/entities/{entityId}/summary", new { accountId, year, month }),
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
