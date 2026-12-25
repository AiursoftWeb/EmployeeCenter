using System.Text;
using System.Text.Json;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Services;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class AiAssistantStreamTests : TestBase
{
    private static async Task<string> GetAntiCsrfTokenAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html,
            @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(match.Success, $"Could not find anti-CSRF token on {url}");
        return match.Groups[1].Value;
    }

    [TestMethod]
    public async Task StreamEndpoint_PushesToolProgressAndTokenDeltas_AndIsolatesOwners()
    {
        var step = 0;
        var streamOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var providerBuilder = WebApplication.CreateSlimBuilder();
        providerBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var provider = providerBuilder.Build();
        provider.MapPost("/v1/chat/completions", async ctx =>
        {
            var currentStep = Interlocked.Increment(ref step);
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";

            if (currentStep == 1)
            {
                await streamOpened.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await ctx.Response.WriteAsync(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"Checking profile...\"},\"finish_reason\":null}]}\n\n");
                await ctx.Response.Body.FlushAsync();

                await ctx.Response.WriteAsync(
                    "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_ec_1\",\"type\":\"function\",\"function\":{\"name\":\"get_my_profile\",\"arguments\":\"{}\"}}]},\"finish_reason\":null}]}\n\n");
                await ctx.Response.WriteAsync(
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\n");
                await ctx.Response.WriteAsync("data: [DONE]\n\n");
                await ctx.Response.Body.FlushAsync();
                return;
            }

            await ctx.Response.WriteAsync(
                "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\",\"content\":\"Your profile is \"},\"finish_reason\":null}]}\n\n");
            await ctx.Response.Body.FlushAsync();
            await Task.Delay(30);
            await ctx.Response.WriteAsync(
                "data: {\"choices\":[{\"delta\":{\"content\":\"**active**.\"},\"finish_reason\":null}]}\n\n");
            await ctx.Response.WriteAsync(
                "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n");
            await ctx.Response.WriteAsync(
                "data: {\"choices\":[],\"usage\":{\"total_tokens\":33}}\n\n");
            await ctx.Response.WriteAsync("data: [DONE]\n\n");
            await ctx.Response.Body.FlushAsync();
        });
        await provider.StartAsync();

        string originalEndpoint = string.Empty;
        string originalModel = string.Empty;
        string originalToken = string.Empty;
        try
        {
            using (var scope = Server!.Services.CreateScope())
            {
                var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
                originalEndpoint = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentInstance);
                originalModel = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentModel);
                originalToken = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentApiToken);
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, $"{provider.Urls.Single()}/v1/chat/completions");
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, "sse-ec-model");
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, string.Empty);
            }

            await LoginAsAdmin();
            var csrf = await GetAntiCsrfTokenAsync(Http, "/");
            using var sendReq = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/SendMessage");
            sendReq.Content = JsonContent.Create(new { Message = "Show my profile", ConversationId = (Guid?)null });
            sendReq.Headers.Add("RequestVerificationToken", csrf);
            var sendResp = await Http.SendAsync(sendReq);
            Assert.AreEqual(HttpStatusCode.OK, sendResp.StatusCode);

            using var sendDoc = JsonDocument.Parse(await sendResp.Content.ReadAsStringAsync());
            var conversationId = sendDoc.RootElement.GetProperty("ConversationId").GetGuid();

            using var streamReq = new HttpRequestMessage(HttpMethod.Get, $"/AiAssistant/Stream?conversationId={conversationId}");
            using var streamResp = await Http.SendAsync(streamReq, HttpCompletionOption.ResponseHeadersRead);
            Assert.AreEqual(HttpStatusCode.OK, streamResp.StatusCode);
            Assert.AreEqual("text/event-stream", streamResp.Content.Headers.ContentType?.MediaType);
            Assert.IsTrue(streamResp.Headers.TryGetValues("X-Accel-Buffering", out var buffering) && buffering.Contains("no"));

            streamOpened.TrySetResult();

            var events = new List<(string EventName, string Data)>();
            await using var bodyStream = await streamResp.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(bodyStream, Encoding.UTF8);
            string? currentEvent = null;
            using var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (await reader.ReadLineAsync(readTimeout.Token) is { } line)
            {
                if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    currentEvent = line[6..].Trim();
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal) && currentEvent is not null)
                {
                    events.Add((currentEvent, line[5..].Trim()));
                    currentEvent = null;
                }
            }

            var deltas = events.Where(e => e.EventName == "delta")
                .Select(e => JsonDocument.Parse(e.Data).RootElement)
                .ToList();
            var snapshots = events.Where(e => e.EventName == "snapshot")
                .Select(e => JsonDocument.Parse(e.Data).RootElement)
                .ToList();

            Assert.IsTrue(deltas.Any(d => d.GetProperty("Reset").GetBoolean()),
                "Expected reset delta frame.");
            var streamedText = string.Concat(deltas
                .Where(d => d.TryGetProperty("Text", out var t) && t.ValueKind == JsonValueKind.String)
                .Select(d => d.GetProperty("Text").GetString()));
            StringAssert.Contains(streamedText, "Your profile is ");
            StringAssert.Contains(streamedText, "**active**.");

            var finalSnapshot = snapshots.Last();
            Assert.AreEqual("Idle", finalSnapshot.GetProperty("State").GetString());
            var assistantMsg = finalSnapshot.GetProperty("Messages").EnumerateArray().Last();
            Assert.AreEqual("assistant", assistantMsg.GetProperty("Role").GetString());
            Assert.AreEqual("Your profile is **active**.", assistantMsg.GetProperty("Content").GetString());

            // Verify another user with CanChatWithAi gets 404 on admin's conversation stream (IDOR isolation).
            await Http.GetAsync("/Account/LogOff");
            var (otherEmail, _) = await RegisterAndLoginAsync();
            using (var scope = Server!.Services.CreateScope())
            {
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
                var roleName = $"AiStreamTestRole-{Guid.NewGuid():N}";
                await roleManager.CreateAsync(new IdentityRole(roleName));
                var role = await roleManager.FindByNameAsync(roleName);
                await roleManager.AddClaimAsync(role!, new Claim(AppPermissions.Type, AppPermissionNames.CanChatWithAi));
                var otherUser = await userManager.FindByEmailAsync(otherEmail);
                await userManager.AddToRoleAsync(otherUser!, roleName);
            }
            await Http.GetAsync("/Account/LogOff");
            var otherLoginToken = await GetAntiCsrfTokenAsync(Http, "/Account/Login");
            var loginResp = await Http.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["EmailOrUserName"] = otherEmail,
                ["Password"] = "Test-Password-123",
                ["__RequestVerificationToken"] = otherLoginToken
            }));
            Assert.AreEqual(HttpStatusCode.Found, loginResp.StatusCode);

            var idorResp = await Http.GetAsync($"/AiAssistant/Stream?conversationId={conversationId}");
            Assert.AreEqual(HttpStatusCode.NotFound, idorResp.StatusCode);
        }
        finally
        {
            streamOpened.TrySetResult();
            if (Server is not null)
            {
                using var scope = Server.Services.CreateScope();
                var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, originalModel);
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, originalToken);
            }
        }
    }
}
