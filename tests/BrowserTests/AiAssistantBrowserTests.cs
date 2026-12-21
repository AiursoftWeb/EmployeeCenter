using System.Text;
using System.Text.Json;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Agent.Tools;
using Microsoft.Playwright;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.EmployeeCenter.Tests.BrowserTests;

[TestClass]
public class AiAssistantBrowserTests : BrowserTestBase
{
    [TestMethod]
    public async Task FloatingWidget_VisibilityFollowsAuthPermissionAndConfig()
    {
        // 1. Anonymous visitor on Login page must not see floating widget.
        await NavigateAsync("/Account/Login");
        await Expect(Page.Locator("#employee-assistant-widget")).ToHaveCountAsync(0);

        // 2. Signed-in user WITHOUT CanChatWithAi must not see floating widget.
        var noAiEmail = $"noai-{Guid.NewGuid():N}@aiursoft.com";
        const string noAiPass = "Test-Password-123!";
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = new User
            {
                UserName = noAiEmail,
                Email = noAiEmail,
                DisplayName = "No AI User",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            Assert.IsTrue((await userManager.CreateAsync(user, noAiPass)).Succeeded);
        }

        await SignInThroughBrowserAsync(noAiEmail, noAiPass);
        await NavigateAsync("/");
        await Expect(Page.Locator("#employee-assistant-widget")).ToHaveCountAsync(0);

        // 3. Admin WITH CanChatWithAi sees floating widget on /, but NOT on standalone /AiAssistant/Index.
        await NavigateAsync("/Account/LogOff");
        await SignInThroughBrowserAsync("admin@default.com", "Admin@123456!");
        await NavigateAsync("/");
        await Expect(Page.Locator("#employee-assistant-toggle")).ToBeVisibleAsync();

        await NavigateAsync("/AiAssistant/Index");
        await Expect(Page.Locator("#employee-assistant-page")).ToBeVisibleAsync();
        await Expect(Page.Locator("#employee-assistant-widget")).ToHaveCountAsync(0);

        // 4. Unconfigured AI endpoint hides floating widget even for Admin.
        var originalEndpoint = await SetSettingAsync(SettingsMap.OpenAiAgentInstance, "not-a-valid-url");
        try
        {
            await NavigateAsync("/");
            await Expect(Page.Locator("#employee-assistant-widget")).ToHaveCountAsync(0);
        }
        finally
        {
            await SetSettingAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    [TestMethod]
    public async Task FloatingWidget_ChatExpandHistoryAndSeamlessFullPageHandoff()
    {
        await using var stub = await StartOpenAiStubAsync((json, _) =>
        {
            var messages = (JArray)json["messages"]!;
            var last = messages.Last();
            if (last["role"]?.Value<string>() == "tool")
            {
                return Task.FromResult<object>(new
                {
                    choices = new[]
                    {
                        new
                        {
                            finish_reason = "stop",
                            message = new
                            {
                                role = "assistant",
                                content = "**Verified Profile Reply** with [Blueprint](/Blueprint/Index) and `code-snippet`."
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
                        finish_reason = "tool_calls",
                        message = new
                        {
                            role = "assistant",
                            content = (string?)null,
                            tool_calls = new[]
                            {
                                new
                                {
                                    id = "call_browser_1",
                                    type = "function",
                                    function = new { name = GetMyProfileAgentTool.ToolName, arguments = "{}" }
                                }
                            }
                        }
                    }
                }
            });
        });

        var originalEndpoint = await SetSettingAsync(SettingsMap.OpenAiAgentInstance, stub.Endpoint);
        try
        {
            await SignInThroughBrowserAsync("admin@default.com", "Admin@123456!");
            await NavigateAsync("/");

            var root = Page.Locator("#employee-assistant-widget");
            var toggleBtn = Page.Locator("#employee-assistant-toggle");
            var panel = Page.Locator("#employee-assistant-panel");

            // Open panel via FAB
            await toggleBtn.ClickAsync();
            await Expect(root).ToHaveClassAsync(new Regex("is-open"));
            await Expect(toggleBtn).ToHaveAttributeAsync("aria-expanded", "true");
            await Expect(panel).ToBeVisibleAsync();

            // Expand panel width and verify CSS width increases
            var normalBox = await panel.BoundingBoxAsync();
            Assert.IsNotNull(normalBox);
            await Page.Locator("#employee-assistant-expand").ClickAsync();
            await Expect(root).ToHaveClassAsync(new Regex("is-expanded"));
            await Expect(Page.Locator("#employee-assistant-expand")).ToHaveAttributeAsync("aria-pressed", "true");
            await Page.WaitForTimeoutAsync(300);
            var expandedBox = await panel.BoundingBoxAsync();
            Assert.IsNotNull(expandedBox);
            Assert.IsTrue(expandedBox.Width > normalBox.Width,
                $"Expected expanded panel width ({expandedBox.Width}) > normal width ({normalBox.Width}).");

            // Send a question and verify Markdown rendering, copy button, and tool badge
            await Page.Locator("#employee-assistant-input").FillAsync("Who am I?");
            await Page.Locator("#employee-assistant-send").ClickAsync();

            var assistantBubble = Page.Locator("#employee-assistant-chat .ec-assistant-msg-row.is-assistant .ec-assistant-bubble");
            await Expect(assistantBubble).ToContainTextAsync("Verified Profile Reply", new() { Timeout = 15_000 });
            await Expect(assistantBubble.Locator("strong")).ToContainTextAsync("Verified Profile Reply");
            await Expect(Page.Locator("#employee-assistant-chat .ec-assistant-copy-btn")).ToBeVisibleAsync();
            await Expect(Page.Locator("#employee-assistant-chat .ec-assistant-tools-note"))
                .ToContainTextAsync(GetMyProfileAgentTool.ToolName);

            // Verify fullscreen handoff link carries ?conversationId=...
            var fullscreenLink = Page.Locator("#employee-assistant-fullscreen");
            await Expect(fullscreenLink).ToHaveAttributeAsync("href", new Regex("conversationId=[0-9a-f-]{36}", RegexOptions.IgnoreCase));

            // Click fullscreen link -> seamless handoff to /AiAssistant/Index with same conversation loaded
            await fullscreenLink.ClickAsync();
            await Expect(Page).ToHaveURLAsync(new Regex("/AiAssistant(?:/Index)?\\?conversationId=[0-9a-f-]{36}", RegexOptions.IgnoreCase));
            await Expect(Page.Locator("#chatMessages .ec-assistant-msg-row.is-assistant .ec-assistant-bubble"))
                .ToContainTextAsync("Verified Profile Reply", new() { Timeout = 15_000 });
            await Expect(Page.Locator("#ec-page-history-list .ec-assistant-history-item")).ToHaveCountAsync(1);

            // Delete conversation from sidebar -> returns to welcome state
            await Page.Locator("#ec-page-history-list .ec-assistant-history-del").First.ClickAsync();
            await Expect(Page.Locator("#ec-page-welcome")).ToBeVisibleAsync();
            await Expect(Page.Locator("#chatMessages .ec-assistant-msg-row")).ToHaveCountAsync(0);
        }
        finally
        {
            await SetSettingAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    [TestMethod]
    public async Task FloatingWidget_CanCancelInFlightTurn_AndRecoversFromStaleSessionConversationId()
    {
        var upstreamEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upstreamRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCount = 0;

        await using var stub = await StartOpenAiStubAsync(async (_, ct) =>
        {
            if (Interlocked.Increment(ref requestCount) == 1)
            {
                upstreamEntered.TrySetResult();
                await upstreamRelease.Task.WaitAsync(ct);
            }

            return new
            {
                choices = new[]
                {
                    new { finish_reason = "stop", message = new { role = "assistant", content = "Recovered cleanly!" } }
                }
            };
        });

        var originalEndpoint = await SetSettingAsync(SettingsMap.OpenAiAgentInstance, stub.Endpoint);
        try
        {
            await SignInThroughBrowserAsync("admin@default.com", "Admin@123456!");
            await NavigateAsync("/");

            await Page.Locator("#employee-assistant-toggle").ClickAsync();
            await Page.Locator("#employee-assistant-input").FillAsync("Please take a long time");
            await Page.Locator("#employee-assistant-send").ClickAsync();

            // Wait for cancel button while turn is in flight, then cancel
            await upstreamEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var cancelBtn = Page.Locator("#employee-assistant-cancel");
            await Expect(cancelBtn).ToBeVisibleAsync();
            await cancelBtn.ClickAsync();

            await Expect(Page.Locator("#employee-assistant-status")).ToBeVisibleAsync();
            await Expect(Page.Locator("#employee-assistant-input")).ToBeEnabledAsync();

            // Real bug catcher: delete the active conversation on the server (simulating 30-min idle expiry or
            // deletion from another tab) while the floating widget is ALREADY open with that conversationId,
            // then try sending a message. sendPrompt receives HTTP 404 and MUST clear the stale conversationId
            // instead of trapping the user in permanent 404 errors on every subsequent message.
            var staleId = await Page.EvaluateAsync<string?>(
                "() => JSON.parse(sessionStorage.getItem('employeecenter.floatingAssistant.v1') || '{}').conversationId");
            Assert.IsFalse(string.IsNullOrWhiteSpace(staleId));

            // Delete the conversation server-side behind the widget's back (as if expired or deleted in another tab).
            var deletedOnServer = await Page.EvaluateAsync<bool>(
                """
                async id => {
                    const token = document.querySelector('#employee-assistant-form input[name="__RequestVerificationToken"]').value;
                    const res = await fetch('/AiAssistant/Delete?conversationId=' + encodeURIComponent(id), {
                        method: 'POST',
                        credentials: 'same-origin',
                        headers: { 'RequestVerificationToken': token }
                    });
                    const data = await res.json();
                    return !!data.Deleted;
                }
                """,
                staleId);
            Assert.IsTrue(deletedOnServer);

            await Page.Locator("#employee-assistant-input").FillAsync("Message after server expired conversation");
            await Page.Locator("#employee-assistant-send").ClickAsync();
            await Page.WaitForTimeoutAsync(500);

            var storedAfter = await Page.EvaluateAsync<string?>(
                "() => JSON.parse(sessionStorage.getItem('employeecenter.floatingAssistant.v1') || '{}').conversationId");
            Assert.AreNotEqual(staleId, storedAfter,
                "When SendMessage returns 404 for an expired/deleted conversationId, agent-widget.js must clear the stale conversationId instead of trapping subsequent sends in 404.");
        }
        finally
        {
            upstreamRelease.TrySetResult();
            await SetSettingAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    [TestMethod]
    public async Task AssistantMarkdownSecurity_StripsTrackingImagesUnsafeLinksAndPreservesSameOriginLinks()
    {
        await SignInThroughBrowserAsync("admin@default.com", "Admin@123456!");
        await NavigateAsync("/");

        // 1. Direct DOM sanitization check via window.EmployeeCenterAssistant.sanitizeRenderedAssistantHtml
        var domAudit = await Page.EvaluateAsync<JsonElement>("""
            () => {
                const tpl = document.createElement('template');
                tpl.innerHTML = [
                    '<img id="ext-img" src="https://tracker.evil.example/pixel.png" srcset="https://tracker.evil.example/2x.png 2x" ping="https://tracker.evil.example/ping">',
                    '<img id="same-img" src="/images/logo.png" srcset="/images/logo2x.png 2x" ping="/ping">',
                    '<picture><source id="ext-src" src="https://tracker.evil.example/a.webp"><source id="same-src" src="/images/a.webp"></picture>',
                    '<a id="js-link" href="javascript:alert(1)">XSS</a>',
                    '<a id="data-link" href="data:text/html,<script>alert(1)</script>">Data</a>',
                    '<a id="ext-link" href="https://example.org/docs">External</a>',
                    '<a id="same-link" href="/Blueprint/View/1">Internal</a>'
                ].join('');
                window.EmployeeCenterAssistant.sanitizeRenderedAssistantHtml(tpl.content);
                const host = document.createElement('div');
                host.appendChild(tpl.content);
                return {
                    extImgExists: !!host.querySelector('#ext-img'),
                    extSrcExists: !!host.querySelector('#ext-src'),
                    sameImgSrc: host.querySelector('#same-img')?.getAttribute('src') || null,
                    sameImgReferrerPolicy: host.querySelector('#same-img')?.getAttribute('referrerpolicy') || null,
                    sameImgLoading: host.querySelector('#same-img')?.getAttribute('loading') || null,
                    sameImgHasSrcset: host.querySelector('#same-img')?.hasAttribute('srcset') || false,
                    jsLinkHasHref: host.querySelector('#js-link')?.hasAttribute('href') || false,
                    dataLinkHasHref: host.querySelector('#data-link')?.hasAttribute('href') || false,
                    extLinkTarget: host.querySelector('#ext-link')?.getAttribute('target') || null,
                    extLinkRel: host.querySelector('#ext-link')?.getAttribute('rel') || null,
                    sameLinkTarget: host.querySelector('#same-link')?.getAttribute('target') || null
                };
            }
            """);

        Assert.IsFalse(domAudit.GetProperty("extImgExists").GetBoolean(), "External tracking <img> must be removed.");
        Assert.IsFalse(domAudit.GetProperty("extSrcExists").GetBoolean(), "External <source> must be removed.");
        Assert.AreEqual("no-referrer", domAudit.GetProperty("sameImgReferrerPolicy").GetString());
        Assert.AreEqual("lazy", domAudit.GetProperty("sameImgLoading").GetString());
        Assert.IsFalse(domAudit.GetProperty("sameImgHasSrcset").GetBoolean());
        Assert.IsFalse(domAudit.GetProperty("jsLinkHasHref").GetBoolean(), "javascript: href must be stripped.");
        Assert.IsFalse(domAudit.GetProperty("dataLinkHasHref").GetBoolean(), "data: href must be stripped.");
        Assert.AreEqual("_blank", domAudit.GetProperty("extLinkTarget").GetString());
        StringAssert.Contains(domAudit.GetProperty("extLinkRel").GetString(), "noopener");
        StringAssert.Contains(domAudit.GetProperty("extLinkRel").GetString(), "noreferrer");
        StringAssert.Contains(domAudit.GetProperty("extLinkRel").GetString(), "nofollow");
        Assert.IsNull(domAudit.GetProperty("sameLinkTarget").GetString(),
            "Same-origin links should remain in-app without target=_blank.");

        // 2. Real bug catcher: renderMarkdownSafe calls initializeMarkdownReader WITHOUT openLinksInNewTab: false,
        // which overwrites sanitizeRenderedAssistantHtml's same-origin link policy with target="_blank"!
        var renderedAudit = await Page.EvaluateAsync<JsonElement>("""
            async () => {
                const container = document.createElement('div');
                document.body.appendChild(container);
                window.EmployeeCenterAssistant.renderMarkdownSafe(
                    container,
                    '![tracker](https://tracker.evil.example/p.png)\n\n[Internal](/Blueprint/View/1)\n\n[External](https://example.org/help)\n\n<script>window.__xss=1</script>');
                await new Promise(r => setTimeout(r, 100));
                const imgs = container.querySelectorAll('img').length;
                const scripts = container.querySelectorAll('script').length;
                const links = Array.from(container.querySelectorAll('a'));
                const internalLink = links.find(a => a.textContent === 'Internal');
                const externalLink = links.find(a => a.textContent === 'External');
                const result = {
                    imgs,
                    scripts,
                    xssTriggered: !!window.__xss,
                    internalTarget: internalLink?.getAttribute('target') || null,
                    externalTarget: externalLink?.getAttribute('target') || null,
                    externalRel: externalLink?.getAttribute('rel') || null
                };
                container.remove();
                return result;
            }
            """);

        Assert.AreEqual(0, renderedAudit.GetProperty("imgs").GetInt32(), "External markdown image must be stripped.");
        Assert.AreEqual(0, renderedAudit.GetProperty("scripts").GetInt32(), "Raw <script> tag must not be injected.");
        Assert.IsFalse(renderedAudit.GetProperty("xssTriggered").GetBoolean());
        Assert.AreEqual("_blank", renderedAudit.GetProperty("externalTarget").GetString());
        Assert.IsNull(renderedAudit.GetProperty("internalTarget").GetString(),
            "renderMarkdownSafe must not let initializeMarkdownReader force target='_blank' on same-origin links.");
    }

    [TestMethod]
    public async Task BlueprintEditor_MonacoAndFloatingAssistantCoexistWithoutPageErrors()
    {
        var pageErrors = new List<string>();
        Page.PageError += (_, error) => pageErrors.Add(error);

        await SignInThroughBrowserAsync("admin@default.com", "Admin@123456!");
        await NavigateAsync("/Blueprint/Create");

        // Verify both window.AiursoftMarkdownUi and Monaco load cleanly without AMD hijack
        await Page.WaitForFunctionAsync("() => typeof window.AiursoftMarkdownUi?.renderMarkdown === 'function' && typeof window.monaco?.editor?.create === 'function'",
            null,
            new PageWaitForFunctionOptions { Timeout = 15_000 });

        // Floating widget must also open and work cleanly on the Monaco editor page
        await Expect(Page.Locator("#employee-assistant-widget")).Not.ToHaveClassAsync(new Regex("is-open"));
        await Page.Locator("#employee-assistant-toggle").ClickAsync();
        await Expect(Page.Locator("#employee-assistant-widget")).ToHaveClassAsync(new Regex("is-open"));
        await Expect(Page.Locator("#employee-assistant-panel")).ToBeVisibleAsync();

        // Escape key minimizes the floating widget
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.Locator("#employee-assistant-widget")).Not.ToHaveClassAsync(new Regex("is-open"));

        Assert.AreEqual(0, pageErrors.Count,
            $"Unexpected page errors on /Blueprint/Create with floating widget: {string.Join("; ", pageErrors)}");
    }

    [TestMethod]
    public async Task FloatingWidget_StalePollResponseAfterNewConversation_DoesNotOverwriteOrLockInput()
    {
        var upstreamRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var stub = await StartOpenAiStubAsync(async (_, ct) =>
        {
            await upstreamRelease.Task.WaitAsync(ct);
            return new
            {
                choices = new[]
                {
                    new { finish_reason = "stop", message = new { role = "assistant", content = "Old conversation reply" } }
                }
            };
        });

        var originalEndpoint = await SetSettingAsync(SettingsMap.OpenAiAgentInstance, stub.Endpoint);
        try
        {
            await SignInThroughBrowserAsync("admin@default.com", "Admin@123456!");
            await NavigateAsync("/");

            var releaseDelayedPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pollIntercepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pollFulfilled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var interceptedFirst = 0;

            await Page.RouteAsync("**/AiAssistant/Status*", async route =>
            {
                if (Interlocked.CompareExchange(ref interceptedFirst, 1, 0) == 0)
                {
                    pollIntercepted.TrySetResult();
                    await releaseDelayedPoll.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 200,
                        ContentType = "application/json",
                        Body = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            ConversationId = Guid.NewGuid(),
                            State = "Working",
                            Version = 999,
                            Messages = new[] { new { Role = "user", Content = "STALE_POLL_MESSAGE" } },
                            ActiveProcessEvents = Array.Empty<object>()
                        })
                    });
                    pollFulfilled.TrySetResult();
                    return;
                }

                await route.ContinueAsync();
            });

            await Page.Locator("#employee-assistant-toggle").ClickAsync();
            await Page.Locator("#employee-assistant-input").FillAsync("Start old conversation");
            await Page.Locator("#employee-assistant-send").ClickAsync();

            // Wait until the first Status poll is in flight, then click New Conversation BEFORE it resolves.
            await pollIntercepted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Page.Locator("#employee-assistant-new").ClickAsync();
            await Expect(Page.Locator("#employee-assistant-input")).ToBeEnabledAsync();

            // Now let the stale in-flight poll response resolve and wait for it to finish delivering.
            releaseDelayedPoll.TrySetResult();
            await pollFulfilled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Page.WaitForTimeoutAsync(300);

            // Stale response must NOT overwrite messages or re-lock the composer.
            var isDisabled = await Page.Locator("#employee-assistant-input").IsDisabledAsync();
            Assert.IsFalse(isDisabled, "Stale poll response must NOT re-lock the input box.");
            var chatText = await Page.Locator("#employee-assistant-chat").TextContentAsync() ?? string.Empty;
            Assert.IsFalse(chatText.Contains("STALE_POLL_MESSAGE"),
                $"Stale poll response overwrote the new conversation UI: {chatText}");
            await Expect(Page.Locator("#employee-assistant-welcome")).ToBeVisibleAsync();
        }
        finally
        {
            upstreamRelease.TrySetResult();
            await SetSettingAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    [TestMethod]
    public async Task FloatingWidget_MinimizeStopsPolling_AndReopenDoesNotSpawnDuplicatePollingLoops()
    {
        var upstreamRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var stub = await StartOpenAiStubAsync(async (_, ct) =>
        {
            await upstreamRelease.Task.WaitAsync(ct);
            return new
            {
                choices = new[]
                {
                    new { finish_reason = "stop", message = new { role = "assistant", content = "Done" } }
                }
            };
        });

        var originalEndpoint = await SetSettingAsync(SettingsMap.OpenAiAgentInstance, stub.Endpoint);
        try
        {
            await SignInThroughBrowserAsync("admin@default.com", "Admin@123456!");
            await NavigateAsync("/");

            var statusRequestCount = 0;
            var firstStatusSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await Page.RouteAsync("**/AiAssistant/Status*", async route =>
            {
                Interlocked.Increment(ref statusRequestCount);
                firstStatusSeen.TrySetResult();
                await route.ContinueAsync();
            });

            await Page.Locator("#employee-assistant-toggle").ClickAsync();
            await Page.Locator("#employee-assistant-input").FillAsync("Long running query");
            await Page.Locator("#employee-assistant-send").ClickAsync();
            await firstStatusSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Toggle closed and open 5 times rapidly.
            for (var i = 0; i < 5; i++)
            {
                await Page.Locator("#employee-assistant-minimize").ClickAsync();
                await Page.Locator("#employee-assistant-toggle").ClickAsync();
            }

            // Close the panel and verify polling stops while minimized.
            await Page.Locator("#employee-assistant-minimize").ClickAsync();
            await Page.WaitForTimeoutAsync(200);
            var countWhileMinimizedStart = Volatile.Read(ref statusRequestCount);
            await Page.WaitForTimeoutAsync(1800);
            var countWhileMinimizedEnd = Volatile.Read(ref statusRequestCount);
            Assert.AreEqual(countWhileMinimizedStart, countWhileMinimizedEnd,
                $"Polling must stop when panel is minimized, but issued {countWhileMinimizedEnd - countWhileMinimizedStart} requests while closed.");

            // Reopen panel once and verify only ONE polling loop runs (~1 request per 800ms -> at most 5 in 2.4s).
            await Page.Locator("#employee-assistant-toggle").ClickAsync();
            var countOnReopen = Volatile.Read(ref statusRequestCount);
            await Page.WaitForTimeoutAsync(2400);
            var deltaWhileOpen = Volatile.Read(ref statusRequestCount) - countOnReopen;
            Assert.IsLessThanOrEqualTo(5, deltaWhileOpen,
                $"Reopening panel spawned duplicate polling loops: observed {deltaWhileOpen} Status requests in 2.4s (expected <= 5).");
        }
        finally
        {
            upstreamRelease.TrySetResult();
            await SetSettingAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
        }
    }

    #region Helpers

    private async Task SignInThroughBrowserAsync(string email, string password)
    {
        await NavigateAsync("/Account/Login");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync(email);
        await form.Locator("#Password").FillAsync(password);
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).Not.ToHaveURLAsync(new Regex("/Account/Login", RegexOptions.IgnoreCase));
    }

    private async Task NavigateAsync(string path)
    {
        var response = await Page.GotoAsync(path);
        Assert.IsNotNull(response);
        Assert.IsTrue(response.Ok, $"{path}: HTTP {response.Status}");
    }

    private async Task<string> SetSettingAsync(string key, string value)
    {
        using var scope = Server!.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var previous = await settings.GetSettingValueAsync(key);
        await settings.UpdateSettingAsync(key, value);
        return previous;
    }

    private static async Task<OpenAiStubServer> StartOpenAiStubAsync(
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
