using System.Text.Json;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Agent;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class AiAssistantTests : TestBase
{
    [TestMethod]
    public async Task GetIndex_Anonymous_RedirectsToLogin_AndHomeHidesFloatingWidget()
    {
        await Http.GetAsync("/Account/LogOff");
        var response = await Http.GetAsync("/AiAssistant/Index");
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.IsTrue(response.Headers.Location?.OriginalString.Contains("/Account/Login") ?? false);

        var loginPage = await Http.GetAsync("/Account/Login");
        loginPage.EnsureSuccessStatusCode();
        var loginHtml = await loginPage.Content.ReadAsStringAsync();
        Assert.IsFalse(loginHtml.Contains("employee-assistant-widget"), "Unauthenticated visitors must not see the floating AI assistant widget.");
        Assert.IsFalse(loginHtml.Contains("agent-widget.js"), "Unauthenticated visitors must not load the floating AI assistant script.");
    }

    [TestMethod]
    public async Task GetIndex_Authenticated_ReturnsSuccess()
    {
        await LoginAsAdmin();
        var conversationId = Guid.NewGuid();
        var response = await Http.GetAsync($"/AiAssistant/Index?conversationId={conversationId:D}");
        response.EnsureSuccessStatusCode();
        var content = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(content, "AI Assistant");
        StringAssert.Contains(content, "mathjax/es5/tex-mml-chtml.js");
        StringAssert.Contains(content, "mermaid/dist/mermaid.min.js");
        StringAssert.Contains(content, "highlight.min.js");
        StringAssert.Contains(content, "initializeMarkdownReader");
        StringAssert.Contains(content, "agent-widget.js");
        StringAssert.Contains(content, $"data-initial-conversation-id=\"{conversationId:D}\"");
        StringAssert.Contains(content, "data-copy=\"Copy\"");
        StringAssert.Contains(content, "data-copied=\"Copied\"");
        Assert.IsFalse(content.Contains("employee-assistant-widget"), "Standalone full-page assistant should not render the floating FAB widget.");
    }

    [TestMethod]
    public async Task AiAssistantPermission_Works_AndGatesFloatingWidget()
    {
        // 1. Create a user without CanChatWithAi permission
        await Http.GetAsync("/Account/LogOff");
        var (email, password) = await RegisterAndLoginAsync();

        // 2. Regular user -> /AiAssistant/Index -> Forbidden/Redirect to Unauthorized
        var response = await Http.GetAsync("/AiAssistant/Index");
        Assert.IsTrue(response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.Found);
        if (response.StatusCode == HttpStatusCode.Found)
        {
            var location = response.Headers.Location?.OriginalString ?? string.Empty;
            Assert.IsTrue(location.Contains("/Error/Unauthorized") || location.Contains("AccessDenied") || location.Contains("/Error/Code403"),
                $"Redirected to {location} instead of Unauthorized");
        }

        // Home page must not render floating widget without CanChatWithAi
        var homeWithoutPerm = await Http.GetAsync("/");
        homeWithoutPerm.EnsureSuccessStatusCode();
        var homeWithoutPermHtml = await homeWithoutPerm.Content.ReadAsStringAsync();
        Assert.IsFalse(homeWithoutPermHtml.Contains("employee-assistant-widget"));

        // 3. Grant CanChatWithAi
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

            var roleName = "AiUser";
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                var role = new IdentityRole(roleName);
                await roleManager.CreateAsync(role);
                await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, AppPermissionNames.CanChatWithAi));
            }

            var user = await userManager.FindByEmailAsync(email);
            await userManager.AddToRoleAsync(user!, roleName);
        }

        // 4. Re-login to refresh claims
        await Http.GetAsync("/Account/LogOff");
        await LoginAsAsync(email, password);

        // 5. User with permission -> /AiAssistant/Index -> OK and floating widget rendered on home with full-page link
        response = await Http.GetAsync("/AiAssistant/Index");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var homeWithPerm = await Http.GetAsync("/");
        homeWithPerm.EnsureSuccessStatusCode();
        var homeWithPermHtml = await homeWithPerm.Content.ReadAsStringAsync();
        StringAssert.Contains(homeWithPermHtml, "employee-assistant-widget");
        StringAssert.Contains(homeWithPermHtml, "employee-assistant-fullscreen");
        StringAssert.Contains(homeWithPermHtml, "/AiAssistant");
    }

    [TestMethod]
    public async Task BlueprintEditor_LoadsMarkdownUiBeforeMonacoLoaderOnce()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/Blueprint/Create");
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();

        var markdownUiToken = "uistack-markdown-ui/dist/index.global.js";
        var monacoLoaderToken = "monaco-editor/min/vs/loader.js";

        var firstMarkdownUi = html.IndexOf(markdownUiToken, StringComparison.Ordinal);
        var lastMarkdownUi = html.LastIndexOf(markdownUiToken, StringComparison.Ordinal);
        var monacoLoader = html.IndexOf(monacoLoaderToken, StringComparison.Ordinal);

        Assert.IsGreaterThanOrEqualTo(0, firstMarkdownUi, "Expected uistack-markdown-ui script in Blueprint/Create.");
        Assert.AreEqual(firstMarkdownUi, lastMarkdownUi, "uistack-markdown-ui must not be loaded more than once.");
        Assert.IsGreaterThanOrEqualTo(0, monacoLoader, "Expected Monaco loader.js in Blueprint/Create.");
        Assert.IsLessThan(monacoLoader, firstMarkdownUi, "uistack-markdown-ui must load BEFORE Monaco's AMD loader.js.");
    }

    [TestMethod]
    public async Task Ask_RateLimitedByUserId_ReturnsTooManyRequestsAfter20Requests()
    {
        var originalEndpoint = await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, "not-a-valid-url");
        try
        {
            await LoginAsAdmin();
            var request = new { Question = "Hello" };

            for (var i = 1; i <= AgentRequestLimiter.UserRateLimit; i++)
            {
                var response = await Http.PostAsJsonAsync("/AiAssistant/Ask", request);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"Request {i} should be admitted.");
                var data = await response.Content.ReadFromJsonAsync<JsonDocument>();
                var taskId = data?.RootElement.GetProperty("taskId").GetString();
                Assert.IsFalse(string.IsNullOrEmpty(taskId));

                // Wait for task to finish so the per-user concurrency slot is released before next request.
                for (var poll = 0; poll < 40; poll++)
                {
                    var statusRes = await Http.GetAsync($"/AiAssistant/CheckStatus?taskId={taskId}");
                    statusRes.EnsureSuccessStatusCode();
                    var statusDoc = await statusRes.Content.ReadFromJsonAsync<JsonDocument>();
                    var status = statusDoc?.RootElement.GetProperty("status").GetString();
                    if (status is "Completed" or "Error")
                    {
                        break;
                    }
                    await Task.Delay(50);
                }
            }

            // 21st request within 15 minutes must be rate-limited (429)
            var blockedResponse = await Http.PostAsJsonAsync("/AiAssistant/Ask", request);
            var blockedBody = await blockedResponse.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.TooManyRequests, blockedResponse.StatusCode);
            StringAssert.Contains(blockedBody, "20 questions every 15 minutes");
        }
        finally
        {
            await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    [TestMethod]
    public async Task Ask_ReturnsTaskId_AndStatusCompletedOrError()
    {
        var originalEndpoint = await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, "not-a-valid-url");
        try
        {
            await LoginAsAdmin();
            var request = new { Question = "Hello", History = new List<object>() };

            var startResponse = await Http.PostAsJsonAsync("/AiAssistant/Ask", request);
            startResponse.EnsureSuccessStatusCode();

            var startData = await startResponse.Content.ReadFromJsonAsync<JsonDocument>();
            var taskId = startData?.RootElement.GetProperty("taskId").GetString();
            Assert.IsFalse(string.IsNullOrEmpty(taskId));

            var finished = false;
            for (var i = 0; i < 40; i++)
            {
                var statusResponse = await Http.GetAsync($"/AiAssistant/CheckStatus?taskId={taskId}");
                statusResponse.EnsureSuccessStatusCode();
                var statusData = await statusResponse.Content.ReadFromJsonAsync<JsonDocument>();
                var status = statusData?.RootElement.GetProperty("status").GetString();

                if (status == "Completed")
                {
                    finished = true;
                    Assert.IsTrue(statusData!.RootElement.TryGetProperty("answer", out _));
                    break;
                }
                if (status == "Error")
                {
                    finished = true;
                    Assert.IsTrue(statusData!.RootElement.TryGetProperty("errorMessage", out _));
                    break;
                }

                await Task.Delay(100);
            }

            Assert.IsTrue(finished, "Task did not finish (Completed or Error) within timeout.");
        }
        finally
        {
            await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    [TestMethod]
    public async Task Ask_BackgroundTask_ShouldNotFailDueToDisposedContext()
    {
        var originalEndpoint = await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, "not-a-valid-url");
        try
        {
            await LoginAsAdmin();

            var cache = GetService<IMemoryCache>();
            foreach (var def in SettingsMap.Definitions)
            {
                cache.Remove($"global-setting-{def.Key}");
            }

            var request = new { Question = "Hello", History = new List<object>() };

            var startResponse = await Http.PostAsJsonAsync("/AiAssistant/Ask", request);
            startResponse.EnsureSuccessStatusCode();

            var startData = await startResponse.Content.ReadFromJsonAsync<JsonDocument>();
            var taskId = startData?.RootElement.GetProperty("taskId").GetString();
            Assert.IsNotNull(taskId);

            string? status = null;
            string? errorMessage = null;
            for (var i = 0; i < 40; i++)
            {
                var statusResponse = await Http.GetAsync($"/AiAssistant/CheckStatus?taskId={taskId}");
                statusResponse.EnsureSuccessStatusCode();
                var statusData = await statusResponse.Content.ReadFromJsonAsync<JsonDocument>();

                if (statusData != null)
                {
                    var root = statusData.RootElement;
                    if (root.TryGetProperty("status", out var s))
                        status = s.GetString();
                    if (root.TryGetProperty("errorMessage", out var e))
                        errorMessage = e.GetString();
                }

                if (status is "Completed" or "Error") break;
                await Task.Delay(100);
            }

            if (status == "Error")
            {
                Assert.IsFalse(errorMessage?.Contains("Cannot access a disposed context instance") ?? false,
                    $"Task failed due to disposed context: {errorMessage}");
            }
        }
        finally
        {
            await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    [TestMethod]
    public async Task Ask_CheckStatus_ReturnsCamelCaseJson()
    {
        var originalEndpoint = await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, "not-a-valid-url");
        try
        {
            await LoginAsAdmin();
            var request = new { Question = "Hello", History = new List<object>() };

            var askResponse = await Http.PostAsJsonAsync("/AiAssistant/Ask", request);
            askResponse.EnsureSuccessStatusCode();
            var askContent = await askResponse.Content.ReadAsStringAsync();

            Assert.IsTrue(askContent.Contains("\"taskId\":"), $"Ask response should contain camelCase 'taskId': {askContent}");
            Assert.IsFalse(askContent.Contains("\"TaskId\":"), $"Ask response should NOT contain PascalCase 'TaskId': {askContent}");

            var askData = await askResponse.Content.ReadFromJsonAsync<JsonDocument>();
            var taskId = askData?.RootElement.GetProperty("taskId").GetString();
            Assert.IsNotNull(taskId);

            var statusResponse = await Http.GetAsync($"/AiAssistant/CheckStatus?taskId={taskId}");
            statusResponse.EnsureSuccessStatusCode();
            var statusContent = await statusResponse.Content.ReadAsStringAsync();

            Assert.IsTrue(statusContent.Contains("\"taskId\":"), $"CheckStatus response should contain camelCase 'taskId': {statusContent}");
            Assert.IsTrue(statusContent.Contains("\"status\":"), $"CheckStatus response should contain camelCase 'status': {statusContent}");
            Assert.IsFalse(statusContent.Contains("\"TaskId\":"), $"CheckStatus response should NOT contain PascalCase 'TaskId': {statusContent}");
            Assert.IsFalse(statusContent.Contains("\"Status\":"), $"CheckStatus response should NOT contain PascalCase 'Status': {statusContent}");
        }
        finally
        {
            await SetSettingAndReturnOriginalAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    private async Task<string> SetSettingAndReturnOriginalAsync(string key, string newValue)
    {
        using var scope = Server!.Services.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var previous = await settingsService.GetSettingValueAsync(key);
        await settingsService.UpdateSettingAsync(key, newValue);
        return previous;
    }

    [TestMethod]
    public async Task AiAssistantSystemPrompt_AndOpenAiDefaults_AreSeeded()
    {
        using var scope = Server!.Services.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var prompt = await settingsService.GetSettingValueAsync(SettingsMap.AiAssistantSystemPrompt);
        Assert.IsFalse(string.IsNullOrWhiteSpace(prompt));
        Assert.IsTrue(prompt.Contains("专业AI助手"));

        var endpoint = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiAgentInstance);
        var model = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiAgentModel);
        Assert.AreEqual("https://ollama.aiursoft.com/v1/chat/completions", endpoint);
        Assert.AreEqual("aiursoft-instruct:latest", model);
    }
}
