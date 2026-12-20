namespace Aiursoft.EmployeeCenter.Services.Agent;

public enum AgentLimitStatus
{
    Acquired,
    RateLimited,
    ConcurrencyLimited
}

public sealed record AgentLimitResult(
    AgentLimitStatus Status,
    AgentRequestLimiter.Lease? Lease,
    TimeSpan? RetryAfter = null);

/// <summary>
/// Process-local concurrency and sliding-window rate limiter keyed by authenticated user ID.
/// Default policy: up to 20 starts per 15 minutes per user, at most 1 in-flight run per user,
/// and at most 6 concurrent runs globally.
/// </summary>
public sealed class AgentRequestLimiter(TimeProvider? timeProvider = null)
{
    public const int MaxGlobalConcurrency = 6;
    public const int UserRateLimit = 20;
    public static readonly TimeSpan RateLimitWindow = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly object _sync = new();
    private readonly HashSet<string> _inFlightUsers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedList<DateTimeOffset>> _userStarts = new(StringComparer.Ordinal);
    private int _active;

    public ValueTask<AgentLimitResult> AcquireAsync(string userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        lock (_sync)
        {
            var now = _clock.GetUtcNow();
            Prune(now);

            if (_inFlightUsers.Contains(userId) || _active >= MaxGlobalConcurrency)
            {
                return ValueTask.FromResult(new AgentLimitResult(AgentLimitStatus.ConcurrencyLimited, null));
            }

            if (_userStarts.TryGetValue(userId, out var starts) && starts.Count >= UserRateLimit)
            {
                return ValueTask.FromResult(new AgentLimitResult(
                    AgentLimitStatus.RateLimited,
                    null,
                    ComputeRetryAfter(now, starts.First!.Value, RateLimitWindow)));
            }

            if (starts is null)
            {
                starts = new LinkedList<DateTimeOffset>();
                _userStarts[userId] = starts;
            }

            var startNode = starts.AddLast(now);
            _inFlightUsers.Add(userId);
            _active++;

            return ValueTask.FromResult(new AgentLimitResult(
                AgentLimitStatus.Acquired,
                new Lease(() => Release(userId), () => Refund(userId, startNode))));
        }
    }

    public void ResetForUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        lock (_sync)
        {
            _userStarts.Remove(userId);
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var pair in _userStarts.ToArray())
        {
            while (pair.Value.First is { } first && now - first.Value >= RateLimitWindow)
            {
                pair.Value.RemoveFirst();
            }

            if (pair.Value.Count == 0)
            {
                _userStarts.Remove(pair.Key);
            }
        }
    }

    private static TimeSpan ComputeRetryAfter(DateTimeOffset now, DateTimeOffset oldestStart, TimeSpan window)
    {
        var remaining = window - (now - oldestStart);
        return remaining > TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1);
    }

    private void Release(string userId)
    {
        lock (_sync)
        {
            if (_inFlightUsers.Remove(userId))
            {
                _active = Math.Max(0, _active - 1);
            }
        }
    }

    private void Refund(string userId, LinkedListNode<DateTimeOffset> startNode)
    {
        lock (_sync)
        {
            if (_inFlightUsers.Remove(userId))
            {
                _active = Math.Max(0, _active - 1);
            }

            if (_userStarts.TryGetValue(userId, out var starts) && startNode.List == starts)
            {
                starts.Remove(startNode);
                if (starts.Count == 0)
                {
                    _userStarts.Remove(userId);
                }
            }
        }
    }

    public sealed class Lease(Action release, Action? refund = null) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                release();
            }
        }

        public void CancelAndRefund()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                (refund ?? release)();
            }
        }
    }
}
