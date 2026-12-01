using System.Text;
using Aiursoft.EmployeeCenter.Client;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.Services.Authentication;
using AngleSharp.Html.Parser;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class EmplCliAndSdkTests : TestBase
{
    private string _tempDir = null!;

    [TestInitialize]
    public void CreateTempWorkspace()
    {
        _tempDir = Directory.CreateTempSubdirectory("EmplCliTests-").FullName;
    }

    [TestCleanup]
    public void CleanupTempWorkspace()
    {
        if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private EmplCliEnvironment CreateEnv(
        Dictionary<string, string?>? envVars = null,
        Queue<string>? lines = null,
        Queue<string>? secrets = null)
    {
        var credentialsFile = Path.Combine(_tempDir, ".empl", "auth.json");
        var vars = envVars ?? new Dictionary<string, string?>();
        return new EmplCliEnvironment(
            credentialsFile,
            key => vars.GetValueOrDefault(key),
            () => lines is { Count: > 0 } ? lines.Dequeue() : null,
            () => secrets is { Count: > 0 } ? secrets.Dequeue() : string.Empty);
    }

    private async Task<string> CreateAdminApiKeyAsync()
    {
        await LoginAsAdmin();
        var response = await PostForm("/ApiKeys/Create", new Dictionary<string, string>
        {
            ["Name"] = "CLI Integration Key",
            ["ExpirationDays"] = "30"
        });
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        var usageResponse = await Http.GetAsync(response.Headers.Location!);
        usageResponse.EnsureSuccessStatusCode();
        using var doc = new HtmlParser().ParseDocument(await usageResponse.Content.ReadAsStringAsync());
        return doc.QuerySelector("#new-api-key")!.TextContent.Trim();
    }

    [TestMethod]
    public async Task CliLoginWhoAmIFileUploadDownloadAndLogoutEndToEnd()
    {
        var apiKey = await CreateAdminApiKeyAsync();
        var serverUrl = Http.BaseAddress!.ToString().TrimEnd('/');
        var env = CreateEnv();

        // 1. Login verifies key and writes auth.json with strict Unix permissions.
        var loginResult = await EmplCommandApp.Create(env)
            .TestRunAsync(["login", "--server", serverUrl, "--api-key", apiKey, "--json"]);
        Assert.AreEqual(0, loginResult.ProgramReturn, loginResult.StdErr);
        Assert.AreEqual(string.Empty, loginResult.StdErr);
        Assert.DoesNotContain(apiKey, loginResult.StdOut);
        var loginJson = JObject.Parse(loginResult.StdOut);
        Assert.AreEqual("admin@default.com", loginJson.Value<string>("email"));
        Assert.IsTrue(File.Exists(env.CredentialsFilePath));

        if (!OperatingSystem.IsWindows())
        {
            var dirMode = File.GetUnixFileMode(Path.GetDirectoryName(env.CredentialsFilePath)!);
            var fileMode = File.GetUnixFileMode(env.CredentialsFilePath);
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, dirMode);
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, fileMode);
        }

        // 2. Failed login with bad key must fail, redact key, and preserve existing saved auth.json.
        var badKey = ApiKeyAuthenticationHandler.GenerateRawKey();
        var failedLogin = await EmplCommandApp.Create(env)
            .TestRunAsync(["login", "--server", serverUrl, "--api-key", badKey]);
        Assert.AreEqual(1, failedLogin.ProgramReturn);
        Assert.DoesNotContain(badKey, failedLogin.StdErr);
        Assert.AreEqual(apiKey, EmplCredentials.Load(env.CredentialsFilePath)!.ApiKey);

        // 3. whoami works directly from saved credentials (human & --json).
        var whoAmIHuman = await EmplCommandApp.Create(env).TestRunAsync(["whoami"]);
        Assert.AreEqual(0, whoAmIHuman.ProgramReturn, whoAmIHuman.StdErr);
        StringAssert.Contains(whoAmIHuman.StdOut, "admin@default.com");
        StringAssert.Contains(whoAmIHuman.StdOut, "CLI Integration Key");

        var whoAmIJsonRes = await EmplCommandApp.Create(env).TestRunAsync(["whoami", "--json"]);
        Assert.AreEqual(0, whoAmIJsonRes.ProgramReturn, whoAmIJsonRes.StdErr);
        var whoAmIJson = JObject.Parse(whoAmIJsonRes.StdOut);
        Assert.AreEqual("admin@default.com", whoAmIJson.Value<string>("email"));
        Assert.IsTrue(whoAmIJson["permissions"]!.Any());

        // 4. file upload & file download round-trip via signed vault grant.
        var sourceFile = Path.Combine(_tempDir, "receipt.pdf");
        var expectedBytes = Encoding.UTF8.GetBytes("%PDF-1.4\nEmployeeCenter CLI integration test payload\n");
        await File.WriteAllBytesAsync(sourceFile, expectedBytes);

        var uploadResult = await EmplCommandApp.Create(env)
            .TestRunAsync(["file", "upload", "--purpose", "reimbursement", "--file", sourceFile, "--json"]);
        Assert.AreEqual(0, uploadResult.ProgramReturn, uploadResult.StdErr);
        var uploadJson = JObject.Parse(uploadResult.StdOut);
        var relativePath = uploadJson.Value<string>("path");
        var internetPath = uploadJson.Value<string>("internetPath");
        Assert.IsNotNull(relativePath);
        StringAssert.StartsWith(relativePath, "reimbursement/");
        Assert.IsNotNull(internetPath);
        StringAssert.Contains(internetPath, "/download-private/");

        var downloadedFile = Path.Combine(_tempDir, "downloads", "receipt-downloaded.pdf");
        var downloadResult = await EmplCommandApp.Create(env)
            .TestRunAsync(["file", "download", "--url", internetPath, "--output", downloadedFile, "--json"]);
        Assert.AreEqual(0, downloadResult.ProgramReturn, downloadResult.StdErr);
        var downloadJson = JObject.Parse(downloadResult.StdOut);
        Assert.AreEqual(expectedBytes.LongLength, downloadJson.Value<long>("bytes"));
        CollectionAssert.AreEqual(expectedBytes, await File.ReadAllBytesAsync(downloadedFile));

        // 5. logout removes saved credentials and subsequent whoami fails.
        var logoutResult = await EmplCommandApp.Create(env).TestRunAsync(["logout", "--json"]);
        Assert.AreEqual(0, logoutResult.ProgramReturn, logoutResult.StdErr);
        Assert.IsTrue(JObject.Parse(logoutResult.StdOut).Value<bool>("removed"));
        Assert.IsFalse(File.Exists(env.CredentialsFilePath));

        var afterLogout = await EmplCommandApp.Create(env).TestRunAsync(["whoami"]);
        Assert.AreEqual(1, afterLogout.ProgramReturn);
    }

    [TestMethod]
    public async Task CredentialPrecedenceEndpointIsolationAndHttpsValidation()
    {
        var apiKey = await CreateAdminApiKeyAsync();
        var serverUrl = Http.BaseAddress!.ToString().TrimEnd('/');

        // Reject plain HTTP to non-loopback hosts, userinfo, query, fragment.
        Assert.Throws<ArgumentException>(() => EmplCredentials.NormalizeEndpoint("http://employee.aiursoft.com"));
        Assert.Throws<ArgumentException>(() => EmplCredentials.NormalizeEndpoint("https://user:pass@employee.aiursoft.com"));
        Assert.Throws<ArgumentException>(() => EmplCredentials.NormalizeEndpoint("https://employee.aiursoft.com?foo=bar"));
        Assert.Throws<ArgumentException>(() => EmplCredentials.NormalizeEndpoint("https://employee.aiursoft.com#frag"));
        Assert.AreEqual("https://employee.aiursoft.com", EmplCredentials.NormalizeEndpoint("https://employee.aiursoft.com/"));
        Assert.AreEqual("http://localhost:5000", EmplCredentials.NormalizeEndpoint("http://localhost:5000/"));

        // Save credentials for serverUrl.
        var savedEnv = CreateEnv();
        await new EmplCredentials(serverUrl, apiKey).SaveAsync(savedEnv.CredentialsFilePath);

        // Overriding --server to a different endpoint must NOT reuse saved key!
        Assert.Throws<ArgumentException>(() =>
            EmplCredentials.Resolve("https://other.aiursoft.com", null, savedEnv));

        // Env vars override saved credentials.
        var envVars = new Dictionary<string, string?>
        {
            [EmplCredentials.ServerEnvVar] = serverUrl,
            [EmplCredentials.ApiKeyEnvVar] = apiKey
        };
        var envOnly = CreateEnv(envVars);
        var envResult = await EmplCommandApp.Create(envOnly).TestRunAsync(["whoami", "--json"]);
        Assert.AreEqual(0, envResult.ProgramReturn, envResult.StdErr);
        Assert.AreEqual("admin@default.com", JObject.Parse(envResult.StdOut).Value<string>("email"));

        // CLI flags override env vars (e.g., passing an invalid --api-key fails even when env var is valid).
        var badKey = ApiKeyAuthenticationHandler.GenerateRawKey();
        var overrideResult = await EmplCommandApp.Create(envOnly)
            .TestRunAsync(["whoami", "--api-key", badKey]);
        Assert.AreEqual(1, overrideResult.ProgramReturn);
        Assert.DoesNotContain(badKey, overrideResult.StdErr);
    }

    [TestMethod]
    public async Task SdkRejectsCrossOriginDownloadUrl()
    {
        var apiKey = await CreateAdminApiKeyAsync();
        var serverUrl = Http.BaseAddress!.ToString().TrimEnd('/');

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEmployeeCenterSdk(serverUrl);
        services.AddScoped<IEmployeeCenterAccessTokenProvider>(_ => new TestTokenProvider(apiKey));
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<EmployeeCenterApiClient>();

        using var ms = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.DownloadFileAsync("https://evil.example.com/secret.pdf", ms));
    }

    private sealed class TestTokenProvider(string key) : IEmployeeCenterAccessTokenProvider
    {
        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(key);
    }
}
