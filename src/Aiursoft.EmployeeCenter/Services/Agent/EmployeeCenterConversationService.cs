using System.Text;
using System.Threading.Channels;
using Aiursoft.AgentKit;
using Aiursoft.AgentKit.Messages;

namespace Aiursoft.EmployeeCenter.Services.Agent;

// ReSharper disable NotAccessedPositionalProperty.Global
public sealed record AgentProgressEvent(
    long Sequence,
    int Iteration,
    string Kind,
    string Status,
    string? ToolName = null);

public sealed record AgentConversationMessage(
    string Role,
    string Content,
    IReadOnlyList<AgentProgressEvent>? ProcessEvents = null);

public sealed record AgentConversationSnapshot(
    Guid ConversationId,
    string State,
    IReadOnlyList<AgentConversationMessage> Messages,
    string? ErrorMessage,
    long Version,
    IReadOnlyList<AgentProgressEvent>? ActiveProcessEvents = null,
    string? StreamingText = null);

public sealed record AgentConversationStreamEvent(string Kind, string? Text = null, bool Reset = false);

public sealed record AgentConversationSubscription(
    AgentConversationSnapshot InitialSnapshot,
    ChannelReader<AgentConversationStreamEvent> Reader,
    IDisposable Lease);

public sealed record AgentConversationSummary(
    Guid ConversationId,
    string Title,
    string State,
    DateTimeOffset UpdatedAt,
    int TurnCount,
    bool Active);

public sealed record AgentConversationAdmission(
    Guid? ConversationId,
    string? Error,
    TimeSpan? RetryAfter = null);

public sealed record AgentAsyncTaskSnapshot(
    string TaskId,
    string Status,
    string? Answer,
    string? ErrorMessage);

public sealed record AgentTaskAdmission(
    string? TaskId,
    string? Error,
    TimeSpan? RetryAfter = null);
// ReSharper restore NotAccessedPositionalProperty.Global

/// <summary>
/// Process-local, user-isolated conversation and async task store shared by the floating widget,
/// full-page /AiAssistant/Index workspace, /AiAssistant/Ask, and /api/v1/ai/ask.
/// </summary>
public sealed class EmployeeCenterConversationService : IDisposable
{
    public const int MaxGlobalConversations = 200;
    public const int MaxConversationsPerUser = 5;
    public const int MaxTurnsPerConversation = 20;
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);
    private const int MaxHistoryCharacters = 120_000;

    private readonly object _sync = new();
    private readonly Dictionary<Guid, Conversation> _conversations = [];
    private readonly Dictionary<string, AsyncTaskRecord> _tasks = new(StringComparer.Ordinal);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AgentRequestLimiter _limiter;
    private readonly TimeProvider _clock;
    private readonly ILogger<EmployeeCenterConversationService> _logger;
    private readonly CancellationTokenRegistration _stoppingRegistration;
    private bool _stopping;

    public EmployeeCenterConversationService(
        IServiceScopeFactory scopeFactory,
        AgentRequestLimiter limiter,
        IHostApplicationLifetime lifetime,
        TimeProvider clock,
        ILogger<EmployeeCenterConversationService> logger)
    {
        _scopeFactory = scopeFactory;
        _limiter = limiter;
        _clock = clock;
        _logger = logger;
        _stoppingRegistration = lifetime.ApplicationStopping.Register(Stop);
    }

    public async Task<AgentConversationAdmission> SendAsync(
        EmployeeCenterAgentActor actor,
        string message,
        Guid? conversationId,
        string? preferredLanguage,
        string? currentPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(message) || message.Length > 4000)
        {
            return new AgentConversationAdmission(null, "InvalidMessage");
        }

        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            if (_stopping) return new AgentConversationAdmission(null, "Stopping");
            Cleanup();
            if (conversationId.HasValue)
            {
                if (!_conversations.TryGetValue(conversationId.Value, out var existing) ||
                    !string.Equals(existing.OwnerUserId, actor.UserId, StringComparison.Ordinal))
                {
                    return new AgentConversationAdmission(null, "NotFound");
                }

                if (existing.Active)
                {
                    return new AgentConversationAdmission(null, "Busy");
                }

                if (existing.Turns >= MaxTurnsPerConversation ||
                    EstimateHistoryLength(existing.History) >= MaxHistoryCharacters)
                {
                    return new AgentConversationAdmission(null, "Capacity");
                }
            }
        }

        var admission = await _limiter.AcquireAsync(actor.UserId, cancellationToken);
        if (admission.Lease is null)
        {
            var error = admission.Status == AgentLimitStatus.RateLimited ? "RateLimited" : "Busy";
            return new AgentConversationAdmission(null, error, admission.RetryAfter);
        }

        var lease = admission.Lease;
        Conversation conversation;
        IReadOnlyList<TranscriptMessage> historySnapshot;
        int generation;
        ActiveRun activeRun;

        lock (_sync)
        {
            if (_stopping)
            {
                lease.CancelAndRefund();
                return new AgentConversationAdmission(null, "Stopping");
            }

            Cleanup();

            if (conversationId.HasValue)
            {
                if (!_conversations.TryGetValue(conversationId.Value, out conversation!) ||
                    !string.Equals(conversation.OwnerUserId, actor.UserId, StringComparison.Ordinal))
                {
                    lease.CancelAndRefund();
                    return new AgentConversationAdmission(null, "NotFound");
                }

                if (conversation.Active)
                {
                    lease.CancelAndRefund();
                    return new AgentConversationAdmission(null, "Busy");
                }
            }
            else
            {
                if (_conversations.Values.Count(c => c.OwnerUserId == actor.UserId) >= MaxConversationsPerUser)
                {
                    var oldestOwnerIdle = _conversations.Values
                        .Where(c => c.OwnerUserId == actor.UserId && !c.Active)
                        .OrderBy(c => c.UpdatedAt)
                        .FirstOrDefault();
                    if (oldestOwnerIdle is not null)
                    {
                        _conversations.Remove(oldestOwnerIdle.Id);
                    }
                }

                if (_conversations.Count >= MaxGlobalConversations)
                {
                    var oldestIdle = _conversations.Values
                        .Where(c => !c.Active)
                        .OrderBy(c => c.UpdatedAt)
                        .FirstOrDefault();
                    if (oldestIdle is not null)
                    {
                        _conversations.Remove(oldestIdle.Id);
                    }
                }

                if (_conversations.Count >= MaxGlobalConversations ||
                    _conversations.Values.Count(c => c.OwnerUserId == actor.UserId) >= MaxConversationsPerUser)
                {
                    lease.CancelAndRefund();
                    return new AgentConversationAdmission(null, "Capacity");
                }

                conversation = new Conversation(actor.UserId, _clock.GetUtcNow());
                _conversations.Add(conversation.Id, conversation);
            }

            if (conversation.Turns >= MaxTurnsPerConversation ||
                EstimateHistoryLength(conversation.History) >= MaxHistoryCharacters)
            {
                lease.CancelAndRefund();
                return new AgentConversationAdmission(null, "Capacity");
            }

            var trimmed = message.Trim();
            conversation.Active = true;
            conversation.State = "Thinking";
            conversation.ErrorMessage = null;
            conversation.ActiveEvents.Clear();
            conversation.StreamingText.Clear();
            conversation.Generation++;
            conversation.Version++;
            conversation.UpdatedAt = _clock.GetUtcNow();
            if (string.IsNullOrWhiteSpace(conversation.Title))
            {
                conversation.Title = trimmed.Length <= 60 ? trimmed : trimmed[..60] + "…";
            }

            var runCts = new CancellationTokenSource();
            runCts.CancelAfter(TimeSpan.FromMinutes(5));
            activeRun = new ActiveRun(lease, runCts);
            conversation.ActiveRun = activeRun;
            conversation.Messages.Add(new AgentConversationMessage("user", trimmed));
            BroadcastLocked(conversation, new AgentConversationStreamEvent("snapshot"));
            historySnapshot = conversation.History.Select(m => m.DeepCopy()).ToArray();
            generation = conversation.Generation;
        }

        _ = Task.Run(() => RunConversationTurnAsync(
            conversation,
            generation,
            actor,
            message.Trim(),
            historySnapshot,
            preferredLanguage,
            currentPath,
            activeRun));

        return new AgentConversationAdmission(conversation.Id, null);
    }

    public async Task<AgentTaskAdmission> StartLegacyTaskAsync(
        EmployeeCenterAgentActor actor,
        string question,
        IReadOnlyList<EmployeeAgentHistoryEntry>? history,
        string? preferredLanguage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(question) || question.Length > 4000)
        {
            return new AgentTaskAdmission(null, "InvalidMessage");
        }

        if (!EmployeeCenterAgentService.ValidateLegacyHistory(history))
        {
            return new AgentTaskAdmission(null, "InvalidHistory");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var admission = await _limiter.AcquireAsync(actor.UserId, cancellationToken);
        if (admission.Lease is null)
        {
            var error = admission.Status == AgentLimitStatus.RateLimited ? "RateLimited" : "Busy";
            return new AgentTaskAdmission(null, error, admission.RetryAfter);
        }

        var taskId = Guid.NewGuid().ToString("N");
        var record = new AsyncTaskRecord(taskId, actor.UserId, _clock.GetUtcNow());
        lock (_sync)
        {
            Cleanup();
            _tasks[taskId] = record;
        }

        var lease = admission.Lease;
        var legacyHistory = EmployeeCenterAgentService.BuildTranscriptFromLegacyHistory(history);

        _ = Task.Run(async () =>
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var agentService = scope.ServiceProvider.GetRequiredService<EmployeeCenterAgentService>();
                var turn = await agentService.ExecuteTurnAsync(
                    actor,
                    question,
                    legacyHistory,
                    preferredLanguage,
                    currentPath: null,
                    onEvent: null,
                    cancellationToken: timeoutCts.Token);

                lock (_sync)
                {
                    if (turn.Status == EmployeeAgentTurnStatus.Completed)
                    {
                        record.Status = "Completed";
                        record.Answer = turn.Answer;
                    }
                    else
                    {
                        record.Status = "Error";
                        record.ErrorMessage = turn.ErrorCode == "MaxIterations"
                            ? "The assistant reached its step limit before completing this answer."
                            : "Agent failed to respond.";
                    }

                    record.UpdatedAt = _clock.GetUtcNow();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Legacy AI task {TaskId} failed for user {UserId}.", taskId, actor.UserId);
                lock (_sync)
                {
                    record.Status = "Error";
                    record.ErrorMessage = "Agent failed to respond.";
                    record.UpdatedAt = _clock.GetUtcNow();
                }
            }
            finally
            {
                lease.Dispose();
            }
        });

        return new AgentTaskAdmission(taskId, null);
    }

    public AgentAsyncTaskSnapshot? GetLegacyTask(string ownerUserId, string taskId)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId) || string.IsNullOrWhiteSpace(taskId))
        {
            return null;
        }

        lock (_sync)
        {
            Cleanup();
            if (!_tasks.TryGetValue(taskId.Trim(), out var record) ||
                !string.Equals(record.OwnerUserId, ownerUserId, StringComparison.Ordinal))
            {
                return null;
            }

            return new AgentAsyncTaskSnapshot(
                record.TaskId,
                record.Status,
                record.Answer,
                record.ErrorMessage);
        }
    }

    public IReadOnlyList<AgentConversationSummary> ListConversations(string ownerUserId)
    {
        lock (_sync)
        {
            Cleanup();
            return _conversations.Values
                .Where(c => string.Equals(c.OwnerUserId, ownerUserId, StringComparison.Ordinal))
                .OrderByDescending(c => c.UpdatedAt)
                .Select(c => new AgentConversationSummary(
                    c.Id,
                    string.IsNullOrWhiteSpace(c.Title) ? "New conversation" : c.Title,
                    c.State,
                    c.UpdatedAt,
                    c.Turns,
                    c.Active))
                .ToArray();
        }
    }

    public AgentConversationSnapshot? GetStatus(string ownerUserId, Guid conversationId)
    {
        lock (_sync)
        {
            Cleanup();
            if (!_conversations.TryGetValue(conversationId, out var c) ||
                !string.Equals(c.OwnerUserId, ownerUserId, StringComparison.Ordinal))
            {
                return null;
            }

            return BuildSnapshotLocked(c);
        }
    }

    public AgentConversationSubscription? Subscribe(string ownerUserId, Guid conversationId)
    {
        lock (_sync)
        {
            Cleanup();
            if (!_conversations.TryGetValue(conversationId, out var c) ||
                !string.Equals(c.OwnerUserId, ownerUserId, StringComparison.Ordinal))
            {
                return null;
            }

            var channel = Channel.CreateBounded<AgentConversationStreamEvent>(new BoundedChannelOptions(256)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            c.Subscribers.Add(channel);
            var snapshot = BuildSnapshotLocked(c);
            if (!c.Active)
            {
                channel.Writer.TryComplete();
            }

            return new AgentConversationSubscription(
                snapshot,
                channel.Reader,
                new SubscriptionLease(_sync, c, channel));
        }
    }

    private static AgentConversationSnapshot BuildSnapshotLocked(Conversation c) =>
        new(
            c.Id,
            c.State,
            c.Messages.ToArray(),
            c.ErrorMessage,
            c.Version,
            c.Active ? c.ActiveEvents.ToArray() : null,
            c.StreamingText.Length > 0 ? c.StreamingText.ToString() : null);

    public bool Cancel(string ownerUserId, Guid conversationId)
    {
        ActiveRun? toCancel = null;
        lock (_sync)
        {
            Cleanup();
            if (!_conversations.TryGetValue(conversationId, out var c) ||
                !string.Equals(c.OwnerUserId, ownerUserId, StringComparison.Ordinal))
            {
                return false;
            }

            if (c.Active && c.ActiveRun is not null)
            {
                toCancel = c.ActiveRun;
                c.State = "Cancelled";
                c.Active = false;
                c.StreamingText.Clear();
                c.Generation++;
                c.Version++;
                c.UpdatedAt = _clock.GetUtcNow();
                c.ActiveRun = null;
                BroadcastLocked(c, new AgentConversationStreamEvent("snapshot"));
                CompleteSubscribersLocked(c);
            }
        }

        if (toCancel is not null)
        {
            toCancel.TryCancel();
            toCancel.Lease.Dispose();
        }

        return true;
    }

    public bool Delete(string ownerUserId, Guid conversationId)
    {
        ActiveRun? toCancel;
        lock (_sync)
        {
            Cleanup();
            if (!_conversations.TryGetValue(conversationId, out var c) ||
                !string.Equals(c.OwnerUserId, ownerUserId, StringComparison.Ordinal))
            {
                return false;
            }

            toCancel = c.ActiveRun;
            c.ActiveRun = null;
            c.Active = false;
            c.StreamingText.Clear();
            c.Generation++;
            CompleteSubscribersLocked(c);
            _conversations.Remove(conversationId);
        }

        if (toCancel is not null)
        {
            toCancel.TryCancel();
            toCancel.Lease.Dispose();
        }

        return true;
    }

    public void Dispose()
    {
        _stoppingRegistration.Dispose();
        Stop();
    }

    private async Task RunConversationTurnAsync(
        Conversation conversation,
        int generation,
        EmployeeCenterAgentActor actor,
        string question,
        IReadOnlyList<TranscriptMessage> historySnapshot,
        string? preferredLanguage,
        string? currentPath,
        ActiveRun activeRun)
    {
        var recordedEvents = new List<AgentProgressEvent>();
        var cancellationToken = activeRun.Token;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var agentService = scope.ServiceProvider.GetRequiredService<EmployeeCenterAgentService>();

            ValueTask HandleEvent(AgentRunEvent ev, CancellationToken ct)
            {
                var mapped = MapProgressEvent(ev);
                if (mapped is null)
                {
                    return ValueTask.CompletedTask;
                }

                lock (_sync)
                {
                    if (conversation.Generation == generation && conversation.Active)
                    {
                        recordedEvents.Add(mapped);
                        conversation.ActiveEvents.Add(mapped);
                        if (ev.Kind is AgentRunEventKind.ToolCallProposed or AgentRunEventKind.ToolExecutionStarted)
                        {
                            conversation.State = "Working";
                            if (conversation.StreamingText.Length > 0)
                            {
                                conversation.StreamingText.Clear();
                                BroadcastLocked(conversation, new AgentConversationStreamEvent("delta", Reset: true));
                            }
                        }
                        conversation.Version++;
                        conversation.UpdatedAt = _clock.GetUtcNow();
                        BroadcastLocked(conversation, new AgentConversationStreamEvent("snapshot"));
                    }
                }

                return ValueTask.CompletedTask;
            }

            var modelClient = scope.ServiceProvider.GetService<OpenAiCompatibleAgentModelClient>();
            modelClient?.ConfigureTextDeltaObserver((delta, reset, ct) =>
                PublishTextDeltaAsync(conversation, generation, delta, reset, ct));
            EmployeeAgentTurnResult turn;
            try
            {
                turn = await agentService.ExecuteTurnAsync(
                    actor,
                    question,
                    historySnapshot,
                    preferredLanguage,
                    currentPath,
                    HandleEvent,
                    cancellationToken);
            }
            finally
            {
                modelClient?.ConfigureTextDeltaObserver(null);
            }

            lock (_sync)
            {
                if (conversation.Generation != generation)
                {
                    return;
                }

                conversation.Active = false;
                conversation.StreamingText.Clear();
                conversation.UpdatedAt = _clock.GetUtcNow();
                conversation.Version++;
                conversation.ActiveEvents.Clear();

                if (turn.Status == EmployeeAgentTurnStatus.Completed)
                {
                    conversation.State = "Idle";
                    conversation.ErrorMessage = null;
                    conversation.Turns++;
                    conversation.History = turn.Transcript.ToList();
                    conversation.Messages.Add(new AgentConversationMessage(
                        "assistant",
                        turn.Answer,
                        recordedEvents.Count > 0 ? recordedEvents.ToArray() : null));
                }
                else
                {
                    conversation.State = "Failed";
                    conversation.ErrorMessage = turn.ErrorCode ?? "ModelFailure";
                    if (turn.Status == EmployeeAgentTurnStatus.MaxIterations)
                    {
                        conversation.History = turn.Transcript.ToList();
                    }
                }

                DetachRunLocked(conversation, activeRun);
                BroadcastLocked(conversation, new AgentConversationStreamEvent("snapshot"));
                CompleteSubscribersLocked(conversation);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                if (conversation.Generation == generation)
                {
                    conversation.Active = false;
                    conversation.StreamingText.Clear();
                    conversation.State = "Cancelled";
                    conversation.Version++;
                    conversation.UpdatedAt = _clock.GetUtcNow();
                    DetachRunLocked(conversation, activeRun);
                    BroadcastLocked(conversation, new AgentConversationStreamEvent("snapshot"));
                    CompleteSubscribersLocked(conversation);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Agent conversation turn failed for user {UserId}.", actor.UserId);
            lock (_sync)
            {
                if (conversation.Generation == generation)
                {
                    conversation.Active = false;
                    conversation.StreamingText.Clear();
                    conversation.State = "Failed";
                    conversation.ErrorMessage = "ModelFailure";
                    conversation.Version++;
                    conversation.UpdatedAt = _clock.GetUtcNow();
                    DetachRunLocked(conversation, activeRun);
                    BroadcastLocked(conversation, new AgentConversationStreamEvent("snapshot"));
                    CompleteSubscribersLocked(conversation);
                }
            }
        }
        finally
        {
            // Sole owner of CTS disposal: eliminates leaks on Cancel/Delete and prevents
            // ObjectDisposedException races with Stop().
            activeRun.Lease.Dispose();
            activeRun.DisposeCts();
        }
    }

    private static void DetachRunLocked(Conversation conversation, ActiveRun activeRun)
    {
        if (ReferenceEquals(conversation.ActiveRun, activeRun))
        {
            conversation.ActiveRun = null;
        }
    }

    private static AgentProgressEvent? MapProgressEvent(AgentRunEvent ev) => ev.Kind switch
    {
        AgentRunEventKind.ToolCallProposed => new AgentProgressEvent(
            ev.Sequence, ev.Iteration, "ToolCall", "Proposed", ev.ToolCall?.Name ?? ev.ToolName),
        AgentRunEventKind.ToolExecutionStarted => new AgentProgressEvent(
            ev.Sequence, ev.Iteration, "ToolExecution", "Started", ev.ToolName),
        AgentRunEventKind.ToolExecutionCompleted => new AgentProgressEvent(
            ev.Sequence,
            ev.Iteration,
            "ToolExecution",
            ev.ToolOutcome == ToolOutcome.Succeeded ? "Succeeded" : "Failed",
            ev.ToolName),
        _ => null
    };

    private static int EstimateHistoryLength(IEnumerable<TranscriptMessage> messages)
    {
        var total = 0;
        foreach (var msg in messages)
        {
            foreach (var text in msg.Content.OfType<TextBlock>())
            {
                total += text.Text.Length;
            }

            foreach (var tr in msg.ToolResults)
            {
                total += tr.Output?.ToString().Length ?? tr.Error?.Length ?? 0;
            }
        }

        return total;
    }

    private void Cleanup()
    {
        var now = _clock.GetUtcNow();
        foreach (var item in _conversations.Values.ToArray())
        {
            if (!item.Active && now - item.UpdatedAt > IdleTimeout)
            {
                _conversations.Remove(item.Id);
            }
        }

        foreach (var task in _tasks.Values.ToArray())
        {
            if (task.Status != "Processing" && now - task.UpdatedAt > IdleTimeout)
            {
                _tasks.Remove(task.TaskId);
            }
        }
    }

    private void Stop()
    {
        List<ActiveRun> runs = [];
        lock (_sync)
        {
            _stopping = true;
            var now = _clock.GetUtcNow();
            foreach (var c in _conversations.Values)
            {
                if (c.ActiveRun is { } run)
                {
                    runs.Add(run);
                    c.ActiveRun = null;
                    c.Active = false;
                    c.StreamingText.Clear();
                    c.State = "Cancelled";
                    c.Generation++;
                    c.Version++;
                    c.UpdatedAt = now;
                    BroadcastLocked(c, new AgentConversationStreamEvent("snapshot"));
                    CompleteSubscribersLocked(c);
                }
            }
        }

        foreach (var run in runs)
        {
            run.TryCancel();
            run.Lease.Dispose();
        }
    }

    private ValueTask PublishTextDeltaAsync(
        Conversation conversation,
        int generation,
        string delta,
        bool reset,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(delta) && !reset) return ValueTask.CompletedTask;
        lock (_sync)
        {
            if (conversation.Generation != generation || !conversation.Active)
            {
                return ValueTask.CompletedTask;
            }

            if (reset)
            {
                conversation.StreamingText.Clear();
            }

            if (!string.IsNullOrEmpty(delta) && conversation.StreamingText.Length < 24_000)
            {
                var remaining = 24_000 - conversation.StreamingText.Length;
                conversation.StreamingText.Append(delta.Length <= remaining ? delta : delta[..remaining]);
            }

            conversation.UpdatedAt = _clock.GetUtcNow();
            BroadcastLocked(conversation, new AgentConversationStreamEvent("delta", string.IsNullOrEmpty(delta) ? null : delta, reset));
        }

        return ValueTask.CompletedTask;
    }

    private static void BroadcastLocked(Conversation conversation, AgentConversationStreamEvent streamEvent)
    {
        foreach (var subscriber in conversation.Subscribers)
        {
            subscriber.Writer.TryWrite(streamEvent);
        }
    }

    private static void CompleteSubscribersLocked(Conversation conversation)
    {
        foreach (var subscriber in conversation.Subscribers)
        {
            subscriber.Writer.TryComplete();
        }
    }

    private sealed class ActiveRun(AgentRequestLimiter.Lease lease, CancellationTokenSource cts)
    {
        private readonly object _ctsSync = new();
        private bool _ctsDisposed;

        public AgentRequestLimiter.Lease Lease { get; } = lease;
        public CancellationToken Token { get; } = cts.Token;

        public void TryCancel()
        {
            lock (_ctsSync)
            {
                if (_ctsDisposed)
                {
                    return;
                }

                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        public void DisposeCts()
        {
            lock (_ctsSync)
            {
                if (_ctsDisposed)
                {
                    return;
                }

                _ctsDisposed = true;
                cts.Dispose();
            }
        }
    }

    private sealed class Conversation(string ownerUserId, DateTimeOffset createdAt)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string OwnerUserId { get; } = ownerUserId;
        public string Title { get; set; } = string.Empty;
        public string State { get; set; } = "Idle";
        public string? ErrorMessage { get; set; }
        public bool Active { get; set; }
        public int Generation { get; set; }
        public long Version { get; set; }
        public int Turns { get; set; }
        public DateTimeOffset UpdatedAt { get; set; } = createdAt;
        public List<TranscriptMessage> History { get; set; } = [];
        public List<AgentConversationMessage> Messages { get; } = [];
        public List<AgentProgressEvent> ActiveEvents { get; } = [];
        public StringBuilder StreamingText { get; } = new();
        public HashSet<Channel<AgentConversationStreamEvent>> Subscribers { get; } = [];
        public ActiveRun? ActiveRun { get; set; }
    }

    private sealed class SubscriptionLease(
        object sync,
        Conversation conversation,
        Channel<AgentConversationStreamEvent> channel) : IDisposable
    {
        public void Dispose()
        {
            lock (sync)
            {
                conversation.Subscribers.Remove(channel);
            }

            channel.Writer.TryComplete();
        }
    }

    private sealed class AsyncTaskRecord(string taskId, string ownerUserId, DateTimeOffset createdAt)
    {
        public string TaskId { get; } = taskId;
        public string OwnerUserId { get; } = ownerUserId;
        public string Status { get; set; } = "Processing";
        public string? Answer { get; set; }
        public string? ErrorMessage { get; set; }
        public DateTimeOffset UpdatedAt { get; set; } = createdAt;
    }
}
