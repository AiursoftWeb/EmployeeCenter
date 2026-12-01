using System.Net.Sockets;
using Aiursoft.EmployeeCenter.Models.DnsAuditViewModels;
using Aiursoft.EmployeeCenter.Services.DnsAudit;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class DomainAliasRedirectEvaluatorTests
{
    [TestMethod]
    public void AcceptsAnExactPermanentRedirect()
    {
        var result = DomainAliasRedirectEvaluator.Evaluate(
            new Uri("https://alias.example.com/"),
            "https://target.example.com/",
            HttpStatusCode.MovedPermanently,
            new Uri("https://target.example.com/"));

        Assert.IsTrue(result.IsMatch);
        Assert.AreEqual(301, result.StatusCode);
    }

    [TestMethod]
    public void AcceptsStandardTemporaryAndPermanentRedirectCodes()
    {
        foreach (var status in new[]
                 {
                     HttpStatusCode.Found,
                     HttpStatusCode.SeeOther,
                     HttpStatusCode.TemporaryRedirect,
                     HttpStatusCode.PermanentRedirect
                 })
        {
            var result = DomainAliasRedirectEvaluator.Evaluate(
                new Uri("https://alias.example.com/"),
                "https://target.example.com/",
                status,
                new Uri("https://target.example.com/"));
            Assert.IsTrue(result.IsMatch, $"HTTP {(int)status} should be accepted.");
        }
    }

    [TestMethod]
    public void RejectsAHealthyPageThatDoesNotRedirect()
    {
        var result = DomainAliasRedirectEvaluator.Evaluate(
            new Uri("https://alias.example.com/"),
            "https://target.example.com/",
            HttpStatusCode.OK,
            null);

        Assert.IsFalse(result.IsMatch);
        Assert.Contains("HTTP 200", result.Details);
    }

    [TestMethod]
    public void RejectsAnImpreciseRedirectTarget()
    {
        var result = DomainAliasRedirectEvaluator.Evaluate(
            new Uri("https://alias.example.com/"),
            "https://target.example.com/exact",
            HttpStatusCode.PermanentRedirect,
            new Uri("https://target.example.com/other"));

        Assert.IsFalse(result.IsMatch);
        Assert.AreEqual("https://target.example.com/other", result.ActualTargetUrl);
        Assert.Contains("expects exactly", result.Details);
    }

    [TestMethod]
    public void ResolvesRelativeLocationsBeforeComparing()
    {
        var result = DomainAliasRedirectEvaluator.Evaluate(
            new Uri("https://alias.example.com/"),
            "https://alias.example.com/destination",
            HttpStatusCode.Found,
            new Uri("/destination", UriKind.Relative));

        Assert.IsTrue(result.IsMatch);
    }

    [TestMethod]
    public void TargetUrlMustBeHttpsAndCredentialFree()
    {
        Assert.IsFalse(DomainAliasRedirectEvaluator.TryNormalizeTargetUrl(
            "http://target.example.com/", out _, out _));
        Assert.IsFalse(DomainAliasRedirectEvaluator.TryNormalizeTargetUrl(
            "https://user:password@target.example.com/", out _, out _));
    }

    [TestMethod]
    public void SelectAttemptFamiliesAlternatesIpv4AndIpv6WhenDualStack()
    {
        CollectionAssert.AreEqual(
            new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6, AddressFamily.InterNetwork },
            DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(true, true).ToArray());
        CollectionAssert.AreEqual(
            new[] { AddressFamily.InterNetwork, AddressFamily.InterNetwork, AddressFamily.InterNetwork },
            DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(true, false).ToArray());
        CollectionAssert.AreEqual(
            new[] { AddressFamily.InterNetworkV6, AddressFamily.InterNetworkV6, AddressFamily.InterNetworkV6 },
            DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(false, true).ToArray());
        Assert.IsEmpty(DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(false, false));
    }

    [TestMethod]
    public async Task AliasRetryFallsBackFromTransientIpv4FailureToHealthyIpv6()
    {
        var seenFamilies = new List<AddressFamily>();
        var delays = 0;

        var result = await DomainAliasRedirectRetryPolicy.ExecuteAsync(
            DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(true, true),
            (family, _, _) =>
            {
                seenFamilies.Add(family);
                return Task.FromResult(family == AddressFamily.InterNetwork
                    ? new DomainAliasRedirectResult(false, null, null, "TLS ConnectionReset")
                    : new DomainAliasRedirectResult(true, 302, "https://www.aiursoft.com/", "HTTP 302 match."));
            },
            (_, _) =>
            {
                delays++;
                return Task.CompletedTask;
            });

        Assert.IsTrue(result.IsMatch);
        Assert.AreEqual(302, result.StatusCode);
        Assert.AreEqual(1, delays);
        CollectionAssert.AreEqual(new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 }, seenFamilies);
        Assert.Contains("Succeeded on attempt 2 of 3", result.Details);
        Assert.Contains("Attempt 1 (IPv4): TLS ConnectionReset", result.Details);
        Assert.Contains("Attempt 2 (IPv6): HTTP 302 match.", result.Details);
    }

    [TestMethod]
    [DataRow(200, "Expected an HTTP redirect, but the alias returned HTTP 200 (OK).")]
    [DataRow(302, "The alias redirects to 'https://wrong.example.com/', but EmployeeCenter expects exactly 'https://target.example.com/'.")]
    public async Task AliasRetryStopsImmediatelyOnDefinitiveHttpMismatchWithoutMasking(int statusCode, string details)
    {
        var attempts = 0;
        var delays = 0;

        var result = await DomainAliasRedirectRetryPolicy.ExecuteAsync(
            DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(true, true),
            (_, _, _) =>
            {
                attempts++;
                return Task.FromResult(new DomainAliasRedirectResult(false, statusCode, null, details));
            },
            (_, _) =>
            {
                delays++;
                return Task.CompletedTask;
            });

        Assert.IsFalse(result.IsMatch);
        Assert.AreEqual(statusCode, result.StatusCode);
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(0, delays);
    }

    [TestMethod]
    public async Task AliasRetryRetriesTransient5xxUpToThreeTimesAndCapsDetailsWithinBudget()
    {
        var attempts = 0;
        var delays = 0;

        var result = await DomainAliasRedirectRetryPolicy.ExecuteAsync(
            DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(true, true),
            (_, attempt, _) =>
            {
                attempts++;
                return Task.FromResult(new DomainAliasRedirectResult(
                    false, 503, null, $"failure-{attempt}: " + new string('x', 1200)));
            },
            (_, _) =>
            {
                delays++;
                return Task.CompletedTask;
            });

        Assert.IsFalse(result.IsMatch);
        Assert.AreEqual(3, attempts);
        Assert.AreEqual(2, delays);
        Assert.Contains("All 3 alias redirect attempts failed.", result.Details);
        Assert.Contains("Attempt 1 (IPv4): failure-1", result.Details);
        Assert.Contains("Attempt 2 (IPv6): failure-2", result.Details);
        Assert.Contains("Attempt 3 (IPv4): failure-3", result.Details);
        Assert.IsTrue(result.Details.Length <= DomainAliasRedirectRetryPolicy.MaxDetailsLength);
        Assert.IsTrue(result.Details.Length <= 2000);
    }

    [TestMethod]
    public async Task AliasRetryDoesNotSwallowCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var attempts = 0;

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await DomainAliasRedirectRetryPolicy.ExecuteAsync(
                DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(true, true),
                (_, _, token) =>
                {
                    attempts++;
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(new DomainAliasRedirectResult(false, null, null, "unreachable"));
                },
                (_, _) => throw new AssertFailedException("Cancellation must not retry."),
                cancellation.Token));

        Assert.AreEqual(1, attempts);
    }

    [TestMethod]
    public async Task TargetIpConcurrencyGateSerializesSameIpWhileAllowingDifferentIpsInParallel()
    {
        var gate = new TargetIpConcurrencyGate();
        var sharedIpv4 = IPAddress.Parse("110.42.41.114");
        var mappedIpv6 = sharedIpv4.MapToIPv6();
        var otherIp = IPAddress.Parse("1.1.1.1");

        var currentShared = 0;
        var peakShared = 0;
        var sharedEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = gate.RunAsync(sharedIpv4, async token =>
        {
            var c = Interlocked.Increment(ref currentShared);
            peakShared = Math.Max(peakShared, c);
            sharedEntered.TrySetResult();
            await otherEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await Task.Delay(40, token);
            Interlocked.Decrement(ref currentShared);
            return 1;
        }, CancellationToken.None);

        var t2 = gate.RunAsync(mappedIpv6, async token =>
        {
            var c = Interlocked.Increment(ref currentShared);
            peakShared = Math.Max(peakShared, c);
            await Task.Delay(20, token);
            Interlocked.Decrement(ref currentShared);
            return 2;
        }, CancellationToken.None);

        var tOther = gate.RunAsync(otherIp, async token =>
        {
            await sharedEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            otherEntered.TrySetResult();
            return 3;
        }, CancellationToken.None);

        var outcomes = await Task.WhenAll(t1, t2, tOther);
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, outcomes);
        Assert.AreEqual(1, peakShared);
    }
}
