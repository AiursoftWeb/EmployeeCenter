using System.Net.Http.Headers;
using System.Text.Json;
using Aiursoft.AiurProtocol;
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

    private AiurApiEndpoint Endpoint(string route) => new(_endpoint, route, new { });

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
