using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Agent.Tools;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class AiAssistantEdgeAndLifecycleTests : TestBase
{
    [TestMethod]
    public async Task WebConversationLifecycle_MultiTurnToolProgressAndDelete_WorksEndToEnd()
    {
        var capturedBodies = new ConcurrentQueue<JObject>();
        await using var stub = await StartCustomOpenAiStubAsync((json, _) =>
        {
            capturedBodies.Enqueue(json);
            var messages = (JArray)json["messages"]!;
            var last = messages.Last();
            var lastRole = last["role"]?.Value<string>();
            var lastContent = last["content"]?.Value<string>() ?? string.Empty;

            if (lastRole == "tool")
            {
                return Task.FromResult<object>(new
                {
                    choices = new[]
                    {
                        new
                        {
                            finish_reason = "stop",
                            message = new { role = "assistant", content = $"Profile summary: {lastContent}" }
                        }
                    }
                });
            }

            if (lastContent.Contains("PROFILE_CHECK", StringComparison.Ordinal))
            {
                return Task.FromResult<object>(new
                {
                    choices = new[]
                    {
                        new
                        {
                            finish_reason = "tool_calls",
                            message = new
                            {
                                role = "assistant",
                                content = (string?)null,
                                tool_calls = new[]
                                {
                                    new
                                    {
                                        id = "call_profile_1",
                                        type = "function",
                                        function = new { name = GetMyProfileAgentTool.ToolName, arguments = "{}" }
                                    }
                                }
                            }
                        }
                    }
                });
            }

            return Task.FromResult<object>(new
            {
                choices = new[]
                {
                    new
                    {
                        finish_reason = "stop",
                        message = new { role = "assistant", content = $"Follow-up saw {messages.Count} messages." }
                    }
                }
            });
        });

        var original = await SetOpenAiConfigAsync(stub.Endpoint, "aiursoft-instruct:latest", "test-token");
        try
        {
            await LoginAsAdmin();
            var csrf = await GetAntiCsrfToken("/AiAssistant/Index");

            // Turn 1: triggers get_my_profile tool call
            var turn1Id = await SendWebMessageAsync(csrf, "PROFILE_CHECK", null, "/Blueprint/Index");
            var snap1 = await PollWebStatusUntilSettledAsync(turn1Id);
            Assert.AreEqual("Idle", snap1.RootElement.GetProperty("State").GetString());
            var messages1 = snap1.RootElement.GetProperty("Messages");
            Assert.AreEqual(2, messages1.GetArrayLength());
            var assistantMsg = messages1[1];
            Assert.AreEqual("assistant", assistantMsg.GetProperty("Role").GetString());
            StringAssert.Contains(assistantMsg.GetProperty("Content").GetString(), "admin@default.com");

            var processEvents = assistantMsg.GetProperty("ProcessEvents");
            Assert.IsTrue(processEvents.GetArrayLength() > 0, "Expected recorded tool ProcessEvents.");
            Assert.IsTrue(processEvents.EnumerateArray().Any(e =>
                e.GetProperty("ToolName").GetString() == GetMyProfileAgentTool.ToolName));

            // Conversations list contains this conversation with TurnCount = 1
            var listRes = await Http.GetAsync("/AiAssistant/Conversations");
            listRes.EnsureSuccessStatusCode();
            var listDoc = await listRes.Content.ReadFromJsonAsync<JsonDocument>();
            var convEntry = listDoc!.RootElement.GetProperty("Conversations").EnumerateArray()
                .FirstOrDefault(c => c.GetProperty("ConversationId").GetGuid() == turn1Id);
            Assert.AreEqual(JsonValueKind.Object, convEntry.ValueKind);
            Assert.AreEqual(1, convEntry.GetProperty("TurnCount").GetInt32());

            // Turn 2: multi-turn follow-up on same conversationId carries history to upstream model
            var turn2Id = await SendWebMessageAsync(csrf, "Follow up question", turn1Id, null);
            Assert.AreEqual(turn1Id, turn2Id);
            var snap2 = await PollWebStatusUntilSettledAsync(turn1Id);
            Assert.AreEqual("Idle", snap2.RootElement.GetProperty("State").GetString());
            Assert.AreEqual(4, snap2.RootElement.GetProperty("Messages").GetArrayLength());
            StringAssert.Contains(snap2.RootElement.GetProperty("Messages")[3].GetProperty("Content").GetString(), "Follow-up saw");
            Assert.IsGreaterThanOrEqualTo(3, capturedBodies.Count, "Expected upstream calls for Turn 1 (2 calls) + Turn 2 (1 call).");

            // Delete conversation -> subsequent Status must return 404
            var delReq = new HttpRequestMessage(HttpMethod.Post, $"/AiAssistant/Delete?conversationId={turn1Id:D}");
            delReq.Headers.Add("RequestVerificationToken", csrf);
            var delRes = await Http.SendAsync(delReq);
            delRes.EnsureSuccessStatusCode();
            var delDoc = await delRes.Content.ReadFromJsonAsync<JsonDocument>();
            Assert.IsTrue(delDoc!.RootElement.GetProperty("Deleted").GetBoolean());

            var afterDelStatus = await Http.GetAsync($"/AiAssistant/Status?conversationId={turn1Id:D}");
            Assert.AreEqual(HttpStatusCode.NotFound, afterDelStatus.StatusCode);
        }
        finally
        {
            await RestoreOpenAiConfigAsync(original);
        }
    }

    [TestMethod]
    public async Task WebConversation_CancelInFlightTurnAndPerUserBusyGate_WorkProperly()
    {
        var upstreamEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upstreamRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callNumber = 0;

        await using var stub = await StartCustomOpenAiStubAsync(async (_, ct) =>
        {
            if (Interlocked.Increment(ref callNumber) == 1)
            {
                upstreamEntered.TrySetResult();
                await upstreamRelease.Task.WaitAsync(ct);
            }

            return new
            {
                choices = new[]
                {
                    new
                    {
                        finish_reason = "stop",
                        message = new { role = "assistant", content = "Quick answer after cancel" }
                    }
                }
            };
        });

        var original = await SetOpenAiConfigAsync(stub.Endpoint, "aiursoft-instruct:latest", "test-token");
        try
        {
            await LoginAsAdmin();
            var csrf = await GetAntiCsrfToken("/AiAssistant/Index");

            // Start slow turn
            var convId = await SendWebMessageAsync(csrf, "Slow question", null, null);
            await upstreamEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Concurrent second message by same user must be rejected with 429 Busy
            var busyReq = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/SendMessage")
            {
                Content = JsonContent.Create(new { Message = "Second concurrent message" })
            };
            busyReq.Headers.Add("RequestVerificationToken", csrf);
            var busyRes = await Http.SendAsync(busyReq);
            Assert.AreEqual(HttpStatusCode.TooManyRequests, busyRes.StatusCode);
            var busyDoc = await busyRes.Content.ReadFromJsonAsync<JsonDocument>();
            Assert.AreEqual("Busy", busyDoc!.RootElement.GetProperty("Code").GetString());

            // Cancel the active turn -> releases concurrency slot immediately
            var cancelReq = new HttpRequestMessage(HttpMethod.Post, $"/AiAssistant/Cancel?conversationId={convId:D}");
            cancelReq.Headers.Add("RequestVerificationToken", csrf);
            var cancelRes = await Http.SendAsync(cancelReq);
            cancelRes.EnsureSuccessStatusCode();

            var cancelledSnap = await Http.GetAsync($"/AiAssistant/Status?conversationId={convId:D}");
            cancelledSnap.EnsureSuccessStatusCode();
            var cancelledDoc = await cancelledSnap.Content.ReadFromJsonAsync<JsonDocument>();
            Assert.AreEqual("Cancelled", cancelledDoc!.RootElement.GetProperty("State").GetString());

            // User can immediately start a new turn after cancel
            var followUpId = await SendWebMessageAsync(csrf, "After cancel question", convId, null);
            var settled = await PollWebStatusUntilSettledAsync(followUpId);
            Assert.AreEqual("Idle", settled.RootElement.GetProperty("State").GetString());
            StringAssert.Contains(
                settled.RootElement.GetProperty("Messages").EnumerateArray().Last().GetProperty("Content").GetString(),
                "Quick answer after cancel");
        }
        finally
        {
            upstreamRelease.TrySetResult();
            await RestoreOpenAiConfigAsync(original);
        }
    }

    [TestMethod]
    public async Task WebEndpoints_EnforceCsrfValidationAndCrossUserIdorProtection()
    {
        await using var stub = await StartCustomOpenAiStubAsync((_, _) => Task.FromResult<object>(new
        {
            choices = new[]
            {
                new { finish_reason = "stop", message = new { role = "assistant", content = "Private reply" } }
            }
        }));

        var original = await SetOpenAiConfigAsync(stub.Endpoint, "aiursoft-instruct:latest", "test-token");
        try
        {
            var (emailA, passwordA, _) = await CreateUserWithPermissionsAndApiKeyAsync("idor_a", [AppPermissionNames.CanChatWithAi]);
            await Http.GetAsync("/Account/LogOff");
            await LoginAsAsync(emailA, passwordA);

            // Missing anti-forgery token on SendMessage / Cancel / Delete must be rejected (400 BadRequest).
            var noCsrfSend = await Http.PostAsJsonAsync("/AiAssistant/SendMessage", new { Message = "No CSRF" });
            Assert.AreEqual(HttpStatusCode.BadRequest, noCsrfSend.StatusCode);

            var noCsrfCancel = await Http.PostAsync($"/AiAssistant/Cancel?conversationId={Guid.NewGuid():D}", null);
            Assert.AreEqual(HttpStatusCode.BadRequest, noCsrfCancel.StatusCode);

            var noCsrfDelete = await Http.PostAsync($"/AiAssistant/Delete?conversationId={Guid.NewGuid():D}", null);
            Assert.AreEqual(HttpStatusCode.BadRequest, noCsrfDelete.StatusCode);

            // Create a valid conversation + legacy task as User A
            var csrfA = await GetAntiCsrfToken("/AiAssistant/Index");
            var convIdA = await SendWebMessageAsync(csrfA, "User A secret", null, null);
            await PollWebStatusUntilSettledAsync(convIdA);

            var askA = await Http.PostAsJsonAsync("/AiAssistant/Ask", new { Question = "Legacy secret" });
            askA.EnsureSuccessStatusCode();
            var taskIdA = (await askA.Content.ReadFromJsonAsync<JsonDocument>())!.RootElement.GetProperty("taskId").GetString()!;

            // Switch to Admin (Super Admin!) and attempt IDOR across all conversation & legacy task endpoints
            await Http.GetAsync("/Account/LogOff");
            await LoginAsAdmin();
            var csrfAdmin = await GetAntiCsrfToken("/AiAssistant/Index");

            Assert.AreEqual(HttpStatusCode.NotFound,
                (await Http.GetAsync($"/AiAssistant/Status?conversationId={convIdA:D}")).StatusCode);

            Assert.AreEqual(HttpStatusCode.NotFound,
                (await Http.GetAsync($"/AiAssistant/CheckStatus?taskId={taskIdA}")).StatusCode);

            var hijackSend = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/SendMessage")
            {
                Content = JsonContent.Create(new { Message = "Hijack", ConversationId = convIdA })
            };
            hijackSend.Headers.Add("RequestVerificationToken", csrfAdmin);
            Assert.AreEqual(HttpStatusCode.NotFound, (await Http.SendAsync(hijackSend)).StatusCode);

            var hijackCancel = new HttpRequestMessage(HttpMethod.Post, $"/AiAssistant/Cancel?conversationId={convIdA:D}");
            hijackCancel.Headers.Add("RequestVerificationToken", csrfAdmin);
            Assert.AreEqual(HttpStatusCode.NotFound, (await Http.SendAsync(hijackCancel)).StatusCode);

            var hijackDelete = new HttpRequestMessage(HttpMethod.Post, $"/AiAssistant/Delete?conversationId={convIdA:D}");
            hijackDelete.Headers.Add("RequestVerificationToken", csrfAdmin);
            var hijackDeleteRes = await Http.SendAsync(hijackDelete);
            hijackDeleteRes.EnsureSuccessStatusCode();
            var hijackDeleteDoc = await hijackDeleteRes.Content.ReadFromJsonAsync<JsonDocument>();
            Assert.IsFalse(hijackDeleteDoc!.RootElement.GetProperty("Deleted").GetBoolean());

            // Confirm User A's conversation is still intact
            await Http.GetAsync("/Account/LogOff");
            await LoginAsAsync(emailA, passwordA);
            var stillThere = await Http.GetAsync($"/AiAssistant/Status?conversationId={convIdA:D}");
            Assert.AreEqual(HttpStatusCode.OK, stillThere.StatusCode);
        }
        finally
        {
            await RestoreOpenAiConfigAsync(original);
        }
    }

    [TestMethod]
    public async Task InputValidationAndNullHistory_NeverReturn500()
    {
        // Real bug catcher: both /AiAssistant/Ask and /api/v1/ai/ask call request.History.Select(...)
        // without null-coalescing, causing an unhandled ArgumentNullException (HTTP 500) when a client
        // explicitly sends JSON {"question": "Hello", "history": null}.
        var original = await SetOpenAiConfigAsync("not-a-valid-url", "aiursoft-instruct:latest", "");
        try
        {
            var (email, password, apiKey) = await CreateUserWithPermissionsAndApiKeyAsync("null_hist", [AppPermissionNames.CanChatWithAi]);
            await Http.GetAsync("/Account/LogOff");
            await LoginAsAsync(email, password);
            var csrf = await GetAntiCsrfToken("/AiAssistant/Index");

            // SendMessage rejects empty, >4000 chars, and unconfigured AI with 400
            foreach (var invalidMsg in new[] { "", "   ", new string('x', 4001) })
            {
                var req = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/SendMessage")
                {
                    Content = JsonContent.Create(new { Message = invalidMsg })
                };
                req.Headers.Add("RequestVerificationToken", csrf);
                var res = await Http.SendAsync(req);
                Assert.AreEqual(HttpStatusCode.BadRequest, res.StatusCode);
            }

            var unconfiguredReq = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/SendMessage")
            {
                Content = JsonContent.Create(new { Message = "Valid question while unconfigured" })
            };
            unconfiguredReq.Headers.Add("RequestVerificationToken", csrf);
            var unconfiguredRes = await Http.SendAsync(unconfiguredReq);
            Assert.AreEqual(HttpStatusCode.BadRequest, unconfiguredRes.StatusCode);

            // Web /AiAssistant/Ask with explicit null history must return 200 (not 500 ArgumentNullException)
            var webNullHistReq = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/Ask")
            {
                Content = new StringContent("{\"question\":\"Hello with null history\",\"history\":null}", Encoding.UTF8, "application/json")
            };
            var webNullHistRes = await Http.SendAsync(webNullHistReq);
            Assert.AreEqual(HttpStatusCode.OK, webNullHistRes.StatusCode,
                $"POST /AiAssistant/Ask with history=null returned {(int)webNullHistRes.StatusCode}: {await webNullHistRes.Content.ReadAsStringAsync()}");

            // Wait for per-user concurrency slot to release
            var webTaskId = (await webNullHistRes.Content.ReadFromJsonAsync<JsonDocument>())!.RootElement.GetProperty("taskId").GetString()!;
            for (var i = 0; i < 40; i++)
            {
                var st = await (await Http.GetAsync($"/AiAssistant/CheckStatus?taskId={webTaskId}")).Content.ReadFromJsonAsync<JsonDocument>();
                if (st!.RootElement.GetProperty("status").GetString() is "Completed" or "Error") break;
                await Task.Delay(50);
            }

            // API /api/v1/ai/ask with explicit null history must succeed with 201 Created / Code.JobDone (not 500 ArgumentNullException or 400)
            var apiNullHistReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/ask")
            {
                Content = new StringContent("{\"question\":\"CLI hello with null history\",\"history\":null}", Encoding.UTF8, "application/json")
            };
            apiNullHistReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            var apiNullHistRes = await Http.SendAsync(apiNullHistReq);
            Assert.AreEqual(HttpStatusCode.Created, apiNullHistRes.StatusCode,
                $"POST /api/v1/ai/ask with history=null returned {(int)apiNullHistRes.StatusCode}: {await apiNullHistRes.Content.ReadAsStringAsync()}");
            var apiParsed = await apiNullHistRes.Content.ReadFromJsonAsync<AskAiResponse>();
            Assert.IsNotNull(apiParsed);
            Assert.AreEqual(Code.JobDone, apiParsed.Code);
            Assert.IsFalse(string.IsNullOrWhiteSpace(apiParsed.TaskId));

            // Oversized legacy history must be rejected with 400 (Web) and Code.InvalidInput (API)
            var oversizedHistory = Enumerable.Range(0, 45)
                .Select(i => new { role = "user", content = $"History entry {i}" })
                .ToArray();

            var webOversizedRes = await Http.PostAsJsonAsync("/AiAssistant/Ask", new
            {
                question = "Hello with oversized history",
                history = oversizedHistory
            });
            Assert.AreEqual(HttpStatusCode.BadRequest, webOversizedRes.StatusCode,
                "POST /AiAssistant/Ask with oversized history must return 400 BadRequest.");

            var apiOversizedReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/ask")
            {
                Content = JsonContent.Create(new
                {
                    Question = "CLI hello with oversized history",
                    History = oversizedHistory
                })
            };
            apiOversizedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            var apiOversizedRes = await Http.SendAsync(apiOversizedReq);
            var apiOversizedBody = await apiOversizedRes.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.BadRequest, apiOversizedRes.StatusCode,
                $"POST /api/v1/ai/ask with oversized history must return 400 InvalidInput, got {(int)apiOversizedRes.StatusCode}: {apiOversizedBody}");
        }
        finally
        {
            await RestoreOpenAiConfigAsync(original);
        }
    }

    [TestMethod]
    public async Task AllMonacoEditorPages_LoadMarkdownUiOnceBeforeMonaco_WithAndWithoutFloatingWidget()
    {
        await LoginAsAdmin();

        int serverId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var server = new Server { Hostname = "monaco-test-01.internal", ServerIp = "10.0.1.10" };
            db.Servers.Add(server);
            await db.SaveChangesAsync();
            serverId = server.Id;
        }

        string[] editorUrls = ["/Blueprint/Create", "/Requirements/Create", $"/Servers/Edit/{serverId}"];

        // 1. With floating widget enabled (default configured AI endpoint)
        var original = await SetOpenAiConfigAsync("invalid-endpoint", "", "");
        try
        {
            // Restore default configured values for first pass
            await RestoreOpenAiConfigAsync(original);
            foreach (var url in editorUrls)
            {
                var html = await GetHtmlAsync(url);
                AssertMarkdownUiLoadedOnceBeforeMonaco(html, url);
                StringAssert.Contains(html, "employee-assistant-widget", $"Expected floating widget on {url}.");
            }

            // 2. With AI unconfigured -> floating widget hidden, yet editors MUST still load markdown-ui once before Monaco!
            await SetOpenAiConfigAsync("invalid-endpoint", "", "");
            foreach (var url in editorUrls)
            {
                var html = await GetHtmlAsync(url);
                AssertMarkdownUiLoadedOnceBeforeMonaco(html, url);
                Assert.IsFalse(html.Contains("employee-assistant-widget"),
                    $"Floating widget must be hidden when AI is unconfigured on {url}.");
            }
        }
        finally
        {
            await RestoreOpenAiConfigAsync(original);
            using var cleanupScope = Server!.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var createdServer = await cleanupDb.Servers.FindAsync(serverId);
            if (createdServer is not null)
            {
                cleanupDb.Servers.Remove(createdServer);
                await cleanupDb.SaveChangesAsync();
            }
        }
    }

    #region Helpers

    private static void AssertMarkdownUiLoadedOnceBeforeMonaco(string html, string url)
    {
        const string markdownUiToken = "uistack-markdown-ui/dist/index.global.js";
        const string monacoLoaderToken = "monaco-editor/min/vs/loader.js";

        var firstMarkdownUi = html.IndexOf(markdownUiToken, StringComparison.Ordinal);
        var lastMarkdownUi = html.LastIndexOf(markdownUiToken, StringComparison.Ordinal);
        var monacoLoader = html.IndexOf(monacoLoaderToken, StringComparison.Ordinal);

        Assert.IsGreaterThanOrEqualTo(0, firstMarkdownUi, $"Expected uistack-markdown-ui on {url}.");
        Assert.AreEqual(firstMarkdownUi, lastMarkdownUi, $"uistack-markdown-ui loaded more than once on {url}.");
        Assert.IsGreaterThanOrEqualTo(0, monacoLoader, $"Expected Monaco loader.js on {url}.");
        Assert.IsLessThan(monacoLoader, firstMarkdownUi, $"uistack-markdown-ui must load BEFORE Monaco loader.js on {url}.");
    }

    private async Task<string> GetHtmlAsync(string url)
    {
        var response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<Guid> SendWebMessageAsync(string csrf, string message, Guid? conversationId, string? currentPath)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/SendMessage")
        {
            Content = JsonContent.Create(new { Message = message, ConversationId = conversationId, CurrentPath = currentPath })
        };
        req.Headers.Add("RequestVerificationToken", csrf);
        var res = await Http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var doc = await res.Content.ReadFromJsonAsync<JsonDocument>();
        return doc!.RootElement.GetProperty("ConversationId").GetGuid();
    }

    private async Task<JsonDocument> PollWebStatusUntilSettledAsync(Guid conversationId)
    {
        for (var i = 0; i < 60; i++)
        {
            var res = await Http.GetAsync($"/AiAssistant/Status?conversationId={conversationId:D}");
            res.EnsureSuccessStatusCode();
            var doc = await res.Content.ReadFromJsonAsync<JsonDocument>();
            var state = doc!.RootElement.GetProperty("State").GetString();
            if (state is "Idle" or "Failed" or "Cancelled")
            {
                return doc;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"Conversation {conversationId} did not settle within timeout.");
        throw new InvalidOperationException();
    }

    private async Task<(string Endpoint, string Model, string Token)> SetOpenAiConfigAsync(
        string endpoint,
        string model,
        string token)
    {
        using var scope = Server!.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var prevEndpoint = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentInstance);
        var prevModel = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentModel);
        var prevToken = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentApiToken);

        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, endpoint);
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, model);
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, token);
        return (prevEndpoint, prevModel, prevToken);
    }

    private async Task RestoreOpenAiConfigAsync((string Endpoint, string Model, string Token) previous)
    {
        using var scope = Server!.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, previous.Endpoint);
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, previous.Model);
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, previous.Token);
    }

    private async Task<(string Email, string Password, string RawApiKey)> CreateUserWithPermissionsAndApiKeyAsync(
        string prefix,
        string[] permissions)
    {
        var email = $"{prefix}-{Guid.NewGuid():N}@aiursoft.com";
        var password = "Test-Password-123!";
        var rawKey = ApiKeyAuthenticationHandler.GenerateRawKey();

        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();

        var user = new User
        {
            UserName = email,
            Email = email,
            DisplayName = prefix,
            AvatarRelativePath = User.DefaultAvatarPath
        };
        Assert.IsTrue((await userManager.CreateAsync(user, password)).Succeeded);

        var roleName = $"Role_{prefix}_{Guid.NewGuid():N}";
        var role = new IdentityRole(roleName);
        Assert.IsTrue((await roleManager.CreateAsync(role)).Succeeded);
        foreach (var permission in permissions)
        {
            await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, permission));
        }

        await userManager.AddToRoleAsync(user, roleName);

        db.PersonalApiKeys.Add(new PersonalApiKey
        {
            UserId = user.Id,
            Name = "Test Key",
            Prefix = rawKey[..12],
            KeyHash = ApiKeyAuthenticationHandler.HashKey(rawKey),
            ExpirationTime = DateTime.UtcNow.AddDays(1)
        });
        await db.SaveChangesAsync();

        return (email, password, rawKey);
    }

    private static async Task<OpenAiStubServer> StartCustomOpenAiStubAsync(
        Func<JObject, CancellationToken, Task<object>> responder)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();

        app.MapPost("/v1/chat/completions", async context =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            var json = JObject.Parse(body);
            var responseObj = await responder(json, context.RequestAborted);
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(JsonConvert.SerializeObject(responseObj), context.RequestAborted);
        });

        await app.StartAsync();
        return new OpenAiStubServer(app, $"{app.Urls.First()}/v1/chat/completions");
    }

    private sealed class OpenAiStubServer(WebApplication app, string endpoint) : IAsyncDisposable
    {
        public string Endpoint { get; } = endpoint;

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    #endregion
}
