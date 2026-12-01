using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.DnsAuditViewModels;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.DnsAudit;

public sealed class CloudflareDnsAuditService(
    EmployeeCenterDbContext dbContext,
    GlobalSettingsService settingsService,
    IHttpClientFactory httpClientFactory,
    ILogger<CloudflareDnsAuditService> logger) : IScopedDependency
{
    private const string ApiBaseUrl = "https://api.cloudflare.com/client/v4";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<bool> IsConfiguredAsync()
    {
        var token = await settingsService.GetSettingValueAsync(SettingsMap.CloudflareApiToken);
        return !string.IsNullOrWhiteSpace(token);
    }

    public async Task<string[]> GetZoneNamesAsync(CancellationToken cancellationToken = default)
    {
        var token = await settingsService.GetSettingValueAsync(SettingsMap.CloudflareApiToken);
        if (string.IsNullOrWhiteSpace(token))
            throw new CloudflareDnsAuditException("Cloudflare API token is not configured.");
        using var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(10);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Aiursoft-EmployeeCenter-DnsAudit/1.0");
        var zones = await GetAllPagesAsync<CloudflareZone>(client, "/zones", cancellationToken);
        return zones.Select(zone => DnsAuditAnalyzer.NormalizeDomain(zone.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<DnsAuditReport> AuditAsync(CancellationToken cancellationToken = default)
    {
        var token = await settingsService.GetSettingValueAsync(SettingsMap.CloudflareApiToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new CloudflareDnsAuditException("Cloudflare API token is not configured.");
        }

        var scope = ServiceAuditScope.Deserialize(await settingsService.GetSettingValueAsync(SettingsMap.ServiceAuditScope));
        var services = await dbContext.Services
            .AsNoTracking()
            .Where(service => service.RetiredAt == null)
            .Include(service => service.Server)
            .Include(service => service.FrpsServer)
            .Include(service => service.DnsProvider)
            .ToListAsync(cancellationToken);
        var domainAliases = await dbContext.DomainAliases
            .AsNoTracking()
            .Include(alias => alias.TargetService)
            .ToListAsync(cancellationToken);
        var servers = await dbContext.Servers
            .AsNoTracking()
            .Where(server => server.RetiredAt == null)
            .ToListAsync(cancellationToken);

        services = services.Where(service => !scope.Excludes(service.PrimaryDomain)).ToList();
        domainAliases = domainAliases.Where(alias => !scope.Excludes(alias.Domain)).ToList();
        var registeredDomains = services.Select(service => DnsAuditAnalyzer.NormalizeDomain(service.PrimaryDomain))
            .Concat(domainAliases.Select(alias => DnsAuditAnalyzer.NormalizeDomain(alias.Domain)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Aiursoft-EmployeeCenter-DnsAudit/1.0");

        var zones = await GetAllPagesAsync<CloudflareZone>(client, "/zones", cancellationToken);
        var auditRecords = new List<DnsAuditRecord>();

        if (!scope.AuditAllZones && scope.IncludedZones.Any(included =>
                !zones.Any(zone => DnsAuditAnalyzer.NormalizeDomain(zone.Name) == included)))
            throw new CloudflareDnsAuditException("An included Cloudflare zone is not accessible. Check the audit scope and token permissions.");
        foreach (var zone in zones)
        {
            var records = await GetAllPagesAsync<CloudflareDnsRecord>(
                client,
                $"/zones/{Uri.EscapeDataString(zone.Id)}/dns_records",
                cancellationToken);

            auditRecords.AddRange(records
                .Select(record => new DnsAuditRecord
                {
                    Id = record.Id,
                    ZoneName = zone.Name,
                    Type = record.Type,
                    Name = record.Name,
                    Content = record.Content,
                    Proxied = record.Proxied == true
                }));
        }

        // Cloudflare's API remains the source of truth for zones managed by
        // Cloudflare because public DNS deliberately hides orange-cloud origins.
        // For every registered service outside those zones, query public DNS and
        // feed the observed effective A/AAAA addresses into the same analyzer.
        var zoneNames = zones
            .Select(zone => DnsAuditAnalyzer.NormalizeDomain(zone.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var publicDnsResolutions = await ResolveDomainOutcomesAsync(
            services
                .Select(service => DnsAuditAnalyzer.NormalizeDomain(service.PrimaryDomain))
                .Concat(domainAliases.Select(alias => DnsAuditAnalyzer.NormalizeDomain(alias.Domain)))
                .Where(domain => domain.Length > 0 && !BelongsToAnyZone(domain, zoneNames)),
            cancellationToken);
        foreach (var (domain, resolution) in publicDnsResolutions.Where(pair => pair.Value.Completed))
        {
            auditRecords.AddRange(resolution.Addresses.Select(address => new DnsAuditRecord
            {
                Id = $"public-dns:{domain}:{address}",
                ZoneName = "Public DNS",
                Type = IPAddress.Parse(address).AddressFamily == AddressFamily.InterNetwork ? "A" : "AAAA",
                Name = domain,
                Content = address,
                Proxied = false
            }));
        }

        // Cross-zone CNAME metadata is needed even when its target is not itself audited.
        var cnameTargets = DnsAuditAnalyzer.ResolveCnameTargets(auditRecords);
        auditRecords = auditRecords.Where(record => !scope.Excludes(record.Name) &&
            (scope.DiscoversZone(record.ZoneName) || registeredDomains.Contains(DnsAuditAnalyzer.NormalizeDomain(record.Name)))).ToList();
        var resolvedCnameAddresses = (await ResolveDnsOnlyCnamesAsync(auditRecords.Where(record =>
                !cnameTargets.TryGetValue(DnsAuditAnalyzer.NormalizeDomain(record.Name), out var addresses) || addresses.Count == 0).ToList(), cancellationToken))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (domain, addresses) in cnameTargets.Where(pair => pair.Value.Count > 0))
            resolvedCnameAddresses[domain] = addresses;
        var totalRecordCount = auditRecords.Count;
        var recordNames = auditRecords
            .Select(record => DnsAuditAnalyzer.NormalizeDomain(record.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var publiclyResolvableManagedDomains = await ResolveDomainsAsync(
            services
                .Select(service => DnsAuditAnalyzer.NormalizeDomain(service.PrimaryDomain))
                .Concat(domainAliases.Select(alias => DnsAuditAnalyzer.NormalizeDomain(alias.Domain)))
                .Where(domain => domain.Length > 0 &&
                                 BelongsToAnyZone(domain, zoneNames) &&
                                 !recordNames.Contains(domain)),
            cancellationToken);
        var aliasRedirectResults = await AuditDomainAliasRedirectsAsync(domainAliases, cancellationToken);
        var serviceAvailabilityResults = await AuditServiceAvailabilityAsync(services, cancellationToken);

        return DnsAuditAnalyzer.Analyze(new DnsAuditInput(
            zones.Select(zone => zone.Name).ToList(),
            totalRecordCount,
            auditRecords,
            services,
            servers,
            resolvedCnameAddresses,
            publiclyResolvableManagedDomains.Keys.ToList(),
            publicDnsResolutions
                .Where(pair => pair.Value.Completed)
                .Select(pair => pair.Key)
                .ToList(),
            publicDnsResolutions
                .Where(pair => !pair.Value.Completed)
                .ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.Failure ?? "The public DNS query failed.",
                    StringComparer.OrdinalIgnoreCase),
            domainAliases,
            aliasRedirectResults,
            serviceAvailabilityResults,
            scope));
    }

    private async Task<IReadOnlyDictionary<int, ServiceAvailabilityResult>> AuditServiceAvailabilityAsync(
        IReadOnlyCollection<Service> services,
        CancellationToken cancellationToken)
    {
        var candidates = services
            .Where(ServiceAvailabilityEvaluator.ShouldAudit)
            .Select(service => (
                Service: service,
                Scheme: ServiceAvailabilityEvaluator.GetHttpScheme(service.Protocols)!))
            .ToList();
        var results = new ConcurrentDictionary<int, ServiceAvailabilityResult>();
        var targetIpGate = new TargetIpConcurrencyGate();

        await Parallel.ForEachAsync(
            candidates,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (candidate, token) =>
            {
                var service = candidate.Service;
                var domain = DnsAuditAnalyzer.NormalizeDomain(service.PrimaryDomain);
                if (domain.Length == 0 || domain.StartsWith("*.", StringComparison.Ordinal))
                {
                    results[service.Id] = new ServiceAvailabilityResult(
                        false,
                        null,
                        "The registered service hostname is invalid.");
                    return;
                }

                var uri = new UriBuilder(candidate.Scheme, domain) { Path = "/" }.Uri;
                // Separate handlers and address-family-specific DNS prevent either probe
                // from falling back to the other family or reusing its connection pool.
                async Task<ServiceAvailabilityResult?> ProbeAsync(string clientName, AddressFamily family)
                {
                    var client = httpClientFactory.CreateClient(clientName);
                    bool? published = null;
                    var attempt = 0;
                    var result = await ServiceAvailabilityRetryPolicy.ExecuteAsync(
                        async attemptToken =>
                        {
                            attempt++;
                            var diagnostics = new ServiceAvailabilityDiagnostics();
                            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                            request.Options.Set(ServiceAvailabilityDiagnostics.RequestKey, diagnostics);
                            request.Headers.UserAgent.ParseAdd("Aiursoft-EmployeeCenter-ServiceAudit/1.0");
                            request.Headers.Accept.ParseAdd("text/html,application/json;q=0.9,*/*;q=0.1");
                            var deadlineExceeded = false;
                            ServiceAvailabilityResult Complete(ServiceAvailabilityResult probeResult, Exception? error = null)
                            {
                                var details = diagnostics.Describe(probeResult.Details, error);
                                logger.Log(probeResult.IsHealthy ? LogLevel.Information : LogLevel.Warning,
                                    "Service availability probe {Domain} {AddressFamily} attempt {Attempt}/{MaxAttempts}: {Details}",
                                    domain, family, attempt, ServiceAvailabilityRetryPolicy.MaxAttempts, details);
                                return probeResult with { Details = details };
                            }
                            try
                            {
                                // An authoritative empty answer identifies a missing endpoint.
                                // DNS errors remain failures and use the same retries.
                                published = null;
                                var dnsTimer = Stopwatch.StartNew();
                                IReadOnlyList<IPAddress> addresses;
                                using (var dnsTimeout = CancellationTokenSource.CreateLinkedTokenSource(attemptToken))
                                {
                                    dnsTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                                    try
                                    {
                                        addresses = await new PublicDnsResolver(httpClientFactory)
                                            .ResolveAsync(domain, family, dnsTimeout.Token);
                                    }
                                    catch (OperationCanceledException) when (dnsTimeout.IsCancellationRequested && !attemptToken.IsCancellationRequested)
                                    {
                                        deadlineExceeded = true;
                                        throw;
                                    }
                                }
                                diagnostics.Resolved(addresses, dnsTimer.Elapsed);
                                published = addresses.Count > 0;
                                if (published == false)
                                    return Complete(new ServiceAvailabilityResult(true, null, "Not published in public DNS."));

                                // Serialize probes hitting the same public IP so concurrent checks do not
                                // trip origin or high-defense rate limits; start the HTTP deadline inside the gate.
                                return await targetIpGate.RunAsync(addresses[0], async gateToken =>
                                {
                                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(gateToken);
                                    requestTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                                    try
                                    {
                                        using var response = await client.SendAsync(
                                            request,
                                            HttpCompletionOption.ResponseHeadersRead,
                                            requestTimeout.Token);
                                        diagnostics.ReceivedHeaders();
                                        return Complete(ServiceAvailabilityEvaluator.Evaluate(response.StatusCode));
                                    }
                                    catch (OperationCanceledException) when (requestTimeout.IsCancellationRequested && !gateToken.IsCancellationRequested)
                                    {
                                        deadlineExceeded = true;
                                        throw;
                                    }
                                }, attemptToken);
                            }
                            catch (OperationCanceledException ex) when (!attemptToken.IsCancellationRequested)
                            {
                                return Complete(new ServiceAvailabilityResult(
                                    false,
                                    null,
                                    deadlineExceeded
                                        ? "Request deadline exceeded (10s)."
                                        : "HTTP client timeout."), ex);
                            }
                            catch (HttpRequestException ex)
                            {
                                attemptToken.ThrowIfCancellationRequested();
                                return Complete(new ServiceAvailabilityResult(
                                    false,
                                    null,
                                    "Request failed."), ex);
                            }
                        },
                        async (failedAttempt, delayToken) =>
                        {
                            // Stagger retries so a shared network flap does not make every probe retry in lockstep.
                            var jitter = TimeSpan.FromMilliseconds(Math.Abs(service.Id % 5) * 150);
                            var backoff = failedAttempt == 1 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(3);
                            await Task.Delay(backoff + jitter, delayToken);
                        },
                        token);
                    return published == false ? null : result;
                }

                var families = await Task.WhenAll(
                    ProbeAsync("ServiceAvailabilityAuditIPv4", AddressFamily.InterNetwork),
                    ProbeAsync("ServiceAvailabilityAuditIPv6", AddressFamily.InterNetworkV6));
                var result = ServiceAvailabilityEvaluator.EvaluateDualStack(families[0], families[1]);

                results[service.Id] = result;
                if (!result.IsHealthy)
                {
                    logger.LogWarning(
                        "Service availability audit for '{Domain}' failed after {AttemptCount} attempts: {Details}",
                        domain,
                        ServiceAvailabilityRetryPolicy.MaxAttempts,
                        result.Details);
                }
            });

        return results.ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    private async Task<IReadOnlyDictionary<string, DomainAliasRedirectResult>> AuditDomainAliasRedirectsAsync(
        IReadOnlyCollection<DomainAlias> aliases,
        CancellationToken cancellationToken)
    {
        var results = new ConcurrentDictionary<string, DomainAliasRedirectResult>(StringComparer.OrdinalIgnoreCase);
        var targetIpGate = new TargetIpConcurrencyGate();

        await Parallel.ForEachAsync(
            aliases.Where(alias => alias.Type == DomainAliasType.HttpRedirect),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (alias, token) =>
            {
                var domain = DnsAuditAnalyzer.NormalizeDomain(alias.Domain);
                if (domain.Length == 0 || domain.StartsWith("*.", StringComparison.Ordinal))
                {
                    results[domain] = new DomainAliasRedirectResult(
                        false,
                        null,
                        null,
                        "The registered alias hostname is invalid.");
                    return;
                }

                var sourceUri = new UriBuilder(Uri.UriSchemeHttps, domain) { Path = "/" }.Uri;
                var resolver = new PublicDnsResolver(httpClientFactory);

                async Task<(bool Completed, IReadOnlyList<IPAddress> Addresses, TimeSpan Elapsed)> DiscoverFamilyAsync(AddressFamily family)
                {
                    var timer = Stopwatch.StartNew();
                    using var dnsTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    dnsTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                    try
                    {
                        var addresses = await resolver.ResolveAsync(domain, family, dnsTimeout.Token);
                        return (true, addresses, timer.Elapsed);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !token.IsCancellationRequested)
                    {
                        return (false, [], timer.Elapsed);
                    }
                }

                var discovered = await Task.WhenAll(
                    DiscoverFamilyAsync(AddressFamily.InterNetwork),
                    DiscoverFamilyAsync(AddressFamily.InterNetworkV6));
                var ipv4Discovery = discovered[0];
                var ipv6Discovery = discovered[1];

                var ipv4Possible = !ipv4Discovery.Completed || ipv4Discovery.Addresses.Count > 0;
                var ipv6Possible = !ipv6Discovery.Completed || ipv6Discovery.Addresses.Count > 0;
                var attemptFamilies = DomainAliasRedirectRetryPolicy.SelectAttemptFamilies(ipv4Possible, ipv6Possible);
                if (attemptFamilies.Count == 0)
                {
                    results[domain] = new DomainAliasRedirectResult(
                        false,
                        null,
                        null,
                        $"Public DNS returned no public IPv4 or IPv6 address for '{domain}'.");
                    return;
                }

                var usedInitialIpv4 = false;
                var usedInitialIpv6 = false;
                var result = await DomainAliasRedirectRetryPolicy.ExecuteAsync(
                    attemptFamilies,
                    async (family, attempt, attemptToken) =>
                    {
                        var clientName = family == AddressFamily.InterNetwork
                            ? "DnsAliasAuditIPv4"
                            : "DnsAliasAuditIPv6";
                        var client = httpClientFactory.CreateClient(clientName);
                        var diagnostics = new ServiceAvailabilityDiagnostics();
                        var deadlineExceeded = false;

                        DomainAliasRedirectResult Complete(DomainAliasRedirectResult probeResult, Exception? error = null)
                        {
                            var details = diagnostics.Describe(probeResult.Details, error);
                            logger.Log(probeResult.IsMatch ? LogLevel.Information : LogLevel.Warning,
                                "Domain alias probe {Domain} {AddressFamily} attempt {Attempt}/{MaxAttempts}: {Details}",
                                domain, family, attempt, attemptFamilies.Count, details);
                            return probeResult with { Details = details };
                        }

                        try
                        {
                            IReadOnlyList<IPAddress> addresses;
                            TimeSpan dnsElapsed;
                            if (family == AddressFamily.InterNetwork && !usedInitialIpv4 && ipv4Discovery.Completed && ipv4Discovery.Addresses.Count > 0)
                            {
                                usedInitialIpv4 = true;
                                addresses = ipv4Discovery.Addresses;
                                dnsElapsed = ipv4Discovery.Elapsed;
                            }
                            else if (family == AddressFamily.InterNetworkV6 && !usedInitialIpv6 && ipv6Discovery.Completed && ipv6Discovery.Addresses.Count > 0)
                            {
                                usedInitialIpv6 = true;
                                addresses = ipv6Discovery.Addresses;
                                dnsElapsed = ipv6Discovery.Elapsed;
                            }
                            else
                            {
                                var dnsTimer = Stopwatch.StartNew();
                                using var dnsTimeout = CancellationTokenSource.CreateLinkedTokenSource(attemptToken);
                                dnsTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                                try
                                {
                                    addresses = await resolver.ResolveAsync(domain, family, dnsTimeout.Token);
                                }
                                catch (OperationCanceledException) when (dnsTimeout.IsCancellationRequested && !attemptToken.IsCancellationRequested)
                                {
                                    deadlineExceeded = true;
                                    throw;
                                }
                                dnsElapsed = dnsTimer.Elapsed;
                            }

                            diagnostics.Resolved(addresses, dnsElapsed);
                            if (addresses.Count == 0)
                            {
                                return Complete(new DomainAliasRedirectResult(
                                    false,
                                    null,
                                    null,
                                    $"Public DNS returned no public {DomainAliasRedirectRetryPolicy.FormatFamily(family)} address for '{domain}'."));
                            }

                            return await targetIpGate.RunAsync(addresses[0], async gateToken =>
                            {
                                using var request = new HttpRequestMessage(HttpMethod.Get, sourceUri);
                                request.Options.Set(ServiceAvailabilityDiagnostics.RequestKey, diagnostics);
                                request.Headers.UserAgent.ParseAdd("Aiursoft-EmployeeCenter-DnsAliasAudit/1.0");
                                request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.1");
                                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(gateToken);
                                requestTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                                try
                                {
                                    using var response = await client.SendAsync(
                                        request,
                                        HttpCompletionOption.ResponseHeadersRead,
                                        requestTimeout.Token);
                                    diagnostics.ReceivedHeaders();
                                    return Complete(DomainAliasRedirectEvaluator.Evaluate(
                                        sourceUri,
                                        alias.TargetUrl ?? string.Empty,
                                        response.StatusCode,
                                        response.Headers.Location));
                                }
                                catch (OperationCanceledException) when (requestTimeout.IsCancellationRequested && !gateToken.IsCancellationRequested)
                                {
                                    deadlineExceeded = true;
                                    throw;
                                }
                            }, attemptToken);
                        }
                        catch (OperationCanceledException ex) when (!attemptToken.IsCancellationRequested)
                        {
                            return Complete(new DomainAliasRedirectResult(
                                false,
                                null,
                                null,
                                deadlineExceeded
                                    ? "The alias HTTPS request timed out after 10 seconds."
                                    : "HTTP client timeout."), ex);
                        }
                        catch (HttpRequestException ex)
                        {
                            attemptToken.ThrowIfCancellationRequested();
                            return Complete(new DomainAliasRedirectResult(
                                false,
                                null,
                                null,
                                "The alias HTTPS request failed."), ex);
                        }
                    },
                    async (failedAttempt, delayToken) =>
                    {
                        var jitter = TimeSpan.FromMilliseconds(Math.Abs(alias.Id % 5) * 150);
                        var backoff = failedAttempt == 1 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(3);
                        await Task.Delay(backoff + jitter, delayToken);
                    },
                    token);

                results[domain] = result;
                if (!result.IsMatch)
                {
                    logger.LogWarning(
                        "Domain alias HTTP audit for '{Domain}' failed: {Details}",
                        domain,
                        result.Details);
                }
            });

        return results.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyCollection<string>>> ResolveDnsOnlyCnamesAsync(
        IReadOnlyCollection<DnsAuditRecord> records,
        CancellationToken cancellationToken)
    {
        var domains = records
            .GroupBy(record => DnsAuditAnalyzer.NormalizeDomain(record.Name), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Any(record => record.Type == "CNAME") && group.All(record => !record.Proxied))
            .Select(group => group.Key)
            .ToList();
        return await ResolveDomainsAsync(domains, cancellationToken);
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyCollection<string>>> ResolveDomainsAsync(
        IEnumerable<string> sourceDomains,
        CancellationToken cancellationToken)
    {
        var outcomes = await ResolveDomainOutcomesAsync(sourceDomains, cancellationToken);
        return outcomes
            .Where(pair => pair.Value.Completed && pair.Value.Addresses.Count > 0)
            .ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Addresses,
                StringComparer.OrdinalIgnoreCase);
    }

    private async Task<IReadOnlyDictionary<string, DnsResolutionResult>> ResolveDomainOutcomesAsync(
        IEnumerable<string> sourceDomains,
        CancellationToken cancellationToken)
    {
        var domains = sourceDomains
            .Select(DnsAuditAnalyzer.NormalizeDomain)
            .Where(domain => domain.Length > 0 && !domain.StartsWith("*.", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var result = new ConcurrentDictionary<string, DnsResolutionResult>(StringComparer.OrdinalIgnoreCase);

        await Parallel.ForEachAsync(
            domains,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (domain, token) =>
            {
                using var lookupTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                lookupTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    var addresses = await Dns.GetHostAddressesAsync(domain, lookupTimeout.Token);
                    result[domain] = new DnsResolutionResult(
                        Completed: true,
                        Addresses: addresses.Select(address => address.ToString()).Distinct().ToList(),
                        Failure: null);
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData)
                {
                    // An authoritative negative answer is a successful audit result:
                    // the registered hostname currently has no public address record.
                    result[domain] = new DnsResolutionResult(true, [], null);
                }
                catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Public DNS lookup for '{Domain}' timed out during service audit", domain);
                    result[domain] = new DnsResolutionResult(false, [], "The public DNS lookup timed out after 10 seconds.");
                }
                catch (SocketException ex)
                {
                    logger.LogWarning(ex, "Could not resolve hostname '{Domain}' during service audit", domain);
                    result[domain] = new DnsResolutionResult(
                        false,
                        [],
                        $"The public DNS resolver returned {ex.SocketErrorCode}: {ex.Message}");
                }
            });

        return result.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static bool BelongsToAnyZone(string domain, IReadOnlySet<string> zones)
    {
        return zones.Any(zone =>
            domain.Equals(zone, StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith($".{zone}", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<List<T>> GetAllPagesAsync<T>(
        HttpClient client,
        string path,
        CancellationToken cancellationToken)
    {
        var allResults = new List<T>();
        for (var page = 1; ; page++)
        {
            var separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
            using var response = await client.GetAsync(
                $"{ApiBaseUrl}{path}{separator}page={page}&per_page=100",
                cancellationToken);
            var responseText = await response.Content.ReadAsStringAsync(cancellationToken);
            CloudflareEnvelope<T>? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize<CloudflareEnvelope<T>>(responseText, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new CloudflareDnsAuditException("Cloudflare returned an invalid API response.", ex);
            }

            if (!response.IsSuccessStatusCode || envelope is not { Success: true })
            {
                var error = envelope?.Errors.Count > 0
                    ? string.Join("; ", envelope.Errors.Select(item => item.Message))
                    : $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})";
                throw new CloudflareDnsAuditException($"Cloudflare API request failed: {error}");
            }

            allResults.AddRange(envelope.Result);
            var totalPages = Math.Max(1, envelope.ResultInfo?.TotalPages ?? 1);
            if (page >= totalPages)
            {
                return allResults;
            }
        }
    }

    private sealed class CloudflareEnvelope<T>
    {
        public bool Success { get; init; }
        public List<T> Result { get; init; } = [];
        public List<CloudflareApiError> Errors { get; init; } = [];

        [JsonPropertyName("result_info")]
        public CloudflareResultInfo? ResultInfo { get; init; }
    }

    private sealed class CloudflareApiError
    {
        public string Message { get; init; } = "Unknown Cloudflare API error";
    }

    private sealed class CloudflareResultInfo
    {
        [JsonPropertyName("total_pages")]
        public int TotalPages { get; init; }
    }

    private sealed class CloudflareZone
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
    }

    private sealed class CloudflareDnsRecord
    {
        public required string Id { get; init; }
        public required string Type { get; init; }
        public required string Name { get; init; }
        public required string Content { get; init; }
        public bool? Proxied { get; init; }
    }

    private sealed record DnsResolutionResult(
        bool Completed,
        IReadOnlyCollection<string> Addresses,
        string? Failure);
}

public sealed class CloudflareDnsAuditException : Exception
{
    public CloudflareDnsAuditException(string message) : base(message)
    {
    }

    public CloudflareDnsAuditException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
