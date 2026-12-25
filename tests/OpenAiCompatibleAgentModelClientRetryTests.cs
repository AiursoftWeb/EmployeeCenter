using System.Net.Http.Headers;
using System.Text;
using Aiursoft.AgentKit;
using Aiursoft.AgentKit.Messages;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Agent;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class OpenAiCompatibleAgentModelClientRetryTests
{
    private sealed class TestEmployeeCenterDbContext(DbContextOptions<EmployeeCenterDbContext> options)
        : EmployeeCenterDbContext(options);

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class SequenceHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class FaultySseStream(string initialChunk) : Stream
    {
        private readonly byte[] _chunk = Encoding.UTF8.GetBytes(initialChunk);
        private bool _sentChunk;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentChunk)
            {
                _sentChunk = true;
                _chunk.CopyTo(buffer);
                return ValueTask.FromResult(_chunk.Length);
            }

            throw new IOException("Connection reset mid-stream.");
        }
    }

    private static GlobalSettingsService CreateSettings(string dbName)
    {
        var options = new DbContextOptionsBuilder<EmployeeCenterDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        var db = new TestEmployeeCenterDbContext(options);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"GlobalSettings:{SettingsMap.OpenAiAgentInstance}"] = "https://ollama.example.com/v1/chat/completions",
                [$"GlobalSettings:{SettingsMap.OpenAiAgentModel}"] = "aiursoft-instruct:latest"
            })
            .Build();
        return new GlobalSettingsService(
            db,
            config,
            null!,
            new MemoryCache(new MemoryCacheOptions()),
            DataProtectionProvider.Create("EmployeeCenterRetryTests"),
            NullLogger<GlobalSettingsService>.Instance);
    }

    [TestMethod]
    public async Task RetriesPreHeaderHttpRequestException_UpToTwoTimes_AndStreams()
    {
        var settings = CreateSettings(nameof(RetriesPreHeaderHttpRequestException_UpToTwoTimes_AndStreams));
        var attempts = 0;
        var ssePayload = string.Join("\n", [
            "data: {\"choices\":[{\"delta\":{\"content\":\"Recovered \"},\"finish_reason\":null}]}",
            "",
            "data: {\"choices\":[{\"delta\":{\"content\":\"profile!\"},\"finish_reason\":\"stop\"}]}",
            "",
            "data: [DONE]",
            ""
        ]);

        var handler = new SequenceHandler((_, _) =>
        {
            attempts++;
            if (attempts <= 2)
            {
                throw new HttpRequestException("The SSL connection could not be established.");
            }

            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8)
            };
            msg.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return Task.FromResult(msg);
        });

        var client = new OpenAiCompatibleAgentModelClient(
            new StubHttpClientFactory(handler),
            settings,
            NullLogger<OpenAiCompatibleAgentModelClient>.Instance);

        var received = new List<string>();
        client.ConfigureTextDeltaObserver((delta, _, _) =>
        {
            received.Add(delta);
            return ValueTask.CompletedTask;
        });

        var response = await client.CompleteAsync(
            new AgentModelRequest([TranscriptMessage.User("Retry test")], []),
            CancellationToken.None);

        Assert.AreEqual(3, attempts);
        Assert.AreEqual(AgentFinishReason.Stop, response.FinishReason);
        Assert.AreEqual("Recovered profile!", string.Concat(received));
    }

    [TestMethod]
    public async Task StopsAfterTwoRetries_WhenPreHeaderFailurePersists()
    {
        var settings = CreateSettings(nameof(StopsAfterTwoRetries_WhenPreHeaderFailurePersists));
        var attempts = 0;
        var handler = new SequenceHandler((_, _) =>
        {
            attempts++;
            throw new HttpRequestException("Connection reset by peer.");
        });

        var client = new OpenAiCompatibleAgentModelClient(
            new StubHttpClientFactory(handler),
            settings,
            NullLogger<OpenAiCompatibleAgentModelClient>.Instance);

        await Assert.ThrowsAsync<AgentModelClientException>(async () =>
            await client.CompleteAsync(new AgentModelRequest([TranscriptMessage.User("Fail test")], []), CancellationToken.None));
        Assert.AreEqual(3, attempts);
    }

    [TestMethod]
    public async Task DoesNotRetry_WhenStreamFailsAfterHeadersReceived()
    {
        var settings = CreateSettings(nameof(DoesNotRetry_WhenStreamFailsAfterHeadersReceived));
        var attempts = 0;
        var handler = new SequenceHandler((_, _) =>
        {
            attempts++;
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FaultySseStream(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"Partial\"},\"finish_reason\":null}]}\n\n"))
            };
            msg.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return Task.FromResult(msg);
        });

        var client = new OpenAiCompatibleAgentModelClient(
            new StubHttpClientFactory(handler),
            settings,
            NullLogger<OpenAiCompatibleAgentModelClient>.Instance);

        var received = new List<string>();
        client.ConfigureTextDeltaObserver((delta, _, _) =>
        {
            received.Add(delta);
            return ValueTask.CompletedTask;
        });

        await Assert.ThrowsAsync<AgentModelClientException>(async () =>
            await client.CompleteAsync(new AgentModelRequest([TranscriptMessage.User("Mid-stream fail")], []), CancellationToken.None));
        Assert.AreEqual(1, attempts);
        Assert.AreEqual("Partial", string.Concat(received));
    }

    [TestMethod]
    public async Task RespectsCancellationToken_DuringConnectRetryBackoff()
    {
        var settings = CreateSettings(nameof(RespectsCancellationToken_DuringConnectRetryBackoff));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        var attempts = 0;
        var handler = new SequenceHandler((_, _) =>
        {
            attempts++;
            throw new HttpRequestException("Transient TLS reset.");
        });

        var client = new OpenAiCompatibleAgentModelClient(
            new StubHttpClientFactory(handler),
            settings,
            NullLogger<OpenAiCompatibleAgentModelClient>.Instance);

        await Assert.ThrowsAsync<TaskCanceledException>(async () =>
            await client.CompleteAsync(new AgentModelRequest([TranscriptMessage.User("Cancel during backoff")], []), cts.Token));
        Assert.AreEqual(1, attempts);
    }
}
