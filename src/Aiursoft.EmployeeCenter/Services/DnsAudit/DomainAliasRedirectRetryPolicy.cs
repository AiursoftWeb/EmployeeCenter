using System.Net.Sockets;
using Aiursoft.EmployeeCenter.Models.DnsAuditViewModels;

namespace Aiursoft.EmployeeCenter.Services.DnsAudit;

public static class DomainAliasRedirectRetryPolicy
{
    public const int MaxAttempts = 3;
    // Fits cleanly within ServiceAuditIssue.Details [MaxLength(2000)].
    public const int MaxDetailsLength = 1900;

    public static IReadOnlyList<AddressFamily> SelectAttemptFamilies(bool ipv4Possible, bool ipv6Possible) =>
        (ipv4Possible, ipv6Possible) switch
        {
            (true, true) => [AddressFamily.InterNetwork, AddressFamily.InterNetworkV6, AddressFamily.InterNetwork],
            (true, false) => [AddressFamily.InterNetwork, AddressFamily.InterNetwork, AddressFamily.InterNetwork],
            (false, true) => [AddressFamily.InterNetworkV6, AddressFamily.InterNetworkV6, AddressFamily.InterNetworkV6],
            _ => []
        };

    public static bool IsRetryable(DomainAliasRedirectResult result) =>
        !result.IsMatch && (result.StatusCode is null or >= 500);

    public static async Task<DomainAliasRedirectResult> ExecuteAsync(
        IReadOnlyList<AddressFamily> attemptFamilies,
        Func<AddressFamily, int, CancellationToken, Task<DomainAliasRedirectResult>> probe,
        Func<int, CancellationToken, Task> delayAfterFailure,
        CancellationToken cancellationToken = default)
    {
        if (attemptFamilies.Count == 0)
        {
            throw new ArgumentException("At least one address family attempt is required.", nameof(attemptFamilies));
        }

        var totalAttempts = attemptFamilies.Count;
        DomainAliasRedirectResult? lastResult = null;
        var history = new List<string>(totalAttempts);

        for (var index = 0; index < totalAttempts; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attempt = index + 1;
            var family = attemptFamilies[index];
            lastResult = await probe(family, attempt, cancellationToken);
            history.Add($"Attempt {attempt} ({FormatFamily(family)}): {ServiceAvailabilityDiagnostics.Limit(lastResult.Details, 520)}");

            if (lastResult.IsMatch)
            {
                return attempt == 1
                    ? lastResult with { Details = ServiceAvailabilityDiagnostics.Limit(lastResult.Details, MaxDetailsLength) }
                    : lastResult with
                    {
                        Details = ServiceAvailabilityDiagnostics.Limit(
                            $"Succeeded on attempt {attempt} of {totalAttempts}.\n{string.Join("\n", history)}",
                            MaxDetailsLength)
                    };
            }

            if (!IsRetryable(lastResult))
            {
                return attempt == 1
                    ? lastResult with { Details = ServiceAvailabilityDiagnostics.Limit(lastResult.Details, MaxDetailsLength) }
                    : lastResult with
                    {
                        Details = ServiceAvailabilityDiagnostics.Limit(
                            string.Join("\n", history),
                            MaxDetailsLength)
                    };
            }

            if (attempt < totalAttempts)
            {
                await delayAfterFailure(attempt, cancellationToken);
            }
        }

        return lastResult! with
        {
            Details = ServiceAvailabilityDiagnostics.Limit(
                $"All {totalAttempts} alias redirect attempts failed.\n{string.Join("\n", history)}",
                MaxDetailsLength)
        };
    }

    public static string FormatFamily(AddressFamily family) => family switch
    {
        AddressFamily.InterNetwork => "IPv4",
        AddressFamily.InterNetworkV6 => "IPv6",
        _ => "Auto"
    };
}
