using System.Collections.Concurrent;
using System.Net;

namespace Aiursoft.EmployeeCenter.Services.DnsAudit;

/// <summary>
/// Limits concurrent outbound audit probes targeting the same public IP address
/// so parallel domain checks do not trigger rate limits or firewall resets on a
/// shared origin or high-defense ingress.
/// </summary>
public sealed class TargetIpConcurrencyGate
{
    private readonly int _maxConcurrencyPerIp;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    public TargetIpConcurrencyGate(int maxConcurrencyPerIp = 1)
    {
        if (maxConcurrencyPerIp < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrencyPerIp), "Concurrency limit must be at least 1.");
        }

        _maxConcurrencyPerIp = maxConcurrencyPerIp;
    }

    public async Task<T> RunAsync<T>(
        IPAddress? targetAddress,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        if (targetAddress == null)
        {
            return await action(cancellationToken);
        }

        var normalized = targetAddress.IsIPv4MappedToIPv6
            ? targetAddress.MapToIPv4()
            : targetAddress;
        var semaphore = _gates.GetOrAdd(
            normalized.ToString(),
            _ => new SemaphoreSlim(_maxConcurrencyPerIp, _maxConcurrencyPerIp));

        await semaphore.WaitAsync(cancellationToken);
        try
        {
            return await action(cancellationToken);
        }
        finally
        {
            semaphore.Release();
        }
    }
}
