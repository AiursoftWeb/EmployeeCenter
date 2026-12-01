using System.Text.Json;

namespace Aiursoft.EmployeeCenter.Client;

public sealed record EmplCredentials(string Endpoint, string ApiKey)
{
    public const string ServerEnvVar = "EMPL_SERVER";
    public const string ApiKeyEnvVar = "EMPL_API_KEY";

    public static string DefaultFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".empl", "auth.json");

    public static string NormalizeEndpoint(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) ||
            !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException(
                "Invalid EmployeeCenter server URL. --server expects an HTTPS URL (or HTTP on localhost) without credentials, query, or fragment.");
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
        {
            throw new ArgumentException(
                "Refusing to send a personal API key over plain HTTP to a non-loopback host. Use https:// instead.");
        }

        return uri.AbsoluteUri.TrimEnd('/');
    }

    public static EmplCredentials? Load(string? filePath = null)
    {
        var path = filePath ?? DefaultFilePath;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var saved = JsonSerializer.Deserialize<EmplCredentials>(File.ReadAllText(path));
            if (saved == null || string.IsNullOrWhiteSpace(saved.Endpoint) || string.IsNullOrWhiteSpace(saved.ApiKey))
            {
                throw new JsonException();
            }

            return saved with { Endpoint = NormalizeEndpoint(saved.Endpoint) };
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ArgumentException(
                "Cannot read saved EmployeeCenter authentication. Run 'empl login' to replace it, or supply both --server and --api-key.");
        }
    }

    public static EmplCredentials Resolve(
        string? endpoint,
        string? apiKey,
        EmplCliEnvironment? env = null)
    {
        var environment = env ?? EmplCliEnvironment.Default;
        endpoint = NormalizeOptional(endpoint) ?? NormalizeOptional(environment.GetEnvironmentVariable(ServerEnvVar));
        apiKey = NormalizeOptional(apiKey) ?? NormalizeOptional(environment.GetEnvironmentVariable(ApiKeyEnvVar));

        var saved = endpoint == null || apiKey == null ? Load(environment.CredentialsFilePath) : null;
        var resolvedEndpoint = NormalizeEndpoint(
            endpoint ?? saved?.Endpoint ??
            throw new ArgumentException($"Run 'empl login', or set --server or {ServerEnvVar}."));

        // A stored key belongs strictly to the endpoint verified at login, never a different override.
        var resolvedKey = apiKey ?? (string.Equals(saved?.Endpoint, resolvedEndpoint, StringComparison.OrdinalIgnoreCase)
            ? saved!.ApiKey
            : null);

        if (string.IsNullOrWhiteSpace(resolvedKey))
        {
            throw new ArgumentException($"Run 'empl login', or set --api-key or {ApiKeyEnvVar} for {resolvedEndpoint}.");
        }

        return new EmplCredentials(resolvedEndpoint, resolvedKey);
    }

    public async Task SaveAsync(string? filePath = null)
    {
        var path = filePath ?? DefaultFilePath;
        var directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var stream = new FileStream(temporary, options))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    this,
                    new JsonSerializerOptions { WriteIndented = true });
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    public static bool Delete(string? filePath = null)
    {
        var path = filePath ?? DefaultFilePath;
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
