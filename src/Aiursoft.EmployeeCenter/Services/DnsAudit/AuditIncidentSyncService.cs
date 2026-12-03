using System.Security.Cryptography;
using System.Text;
using Aiursoft.AlertCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.DnsAuditViewModels;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.DnsAudit;

public sealed class AuditIncidentSyncService(
    IAuditIncidentClient client, IAlertCenterSettingsProvider settingsProvider, ILogger<AuditIncidentSyncService> logger)
{
    private const string Source = "EmployeeCenter.ServiceAudit";

    public async Task<bool> SynchronizeAsync(long runId, DnsAuditReport report, DnsAuditReport? previousReport = null)
    {
        try
        {
            var settings = await settingsProvider.GetAsync();
            if (!settings.Enabled) return true;
            settings.Validate();

            // Finish all reads before mutations: active-only pagination shrinks when incidents close.
            var active = await LoadActiveAsync();
            var owned = active.Select(incident => (Incident: incident, Identity: ReadIdentity(incident.Context)))
                .Where(item => item.Identity != null)
                .GroupBy(item => item.Identity!)
                .ToDictionary(group => group.Key, group => group.Select(item => item.Incident)
                    .OrderBy(item => item.ReceivedAtUtc).ThenBy(item => item.IncidentId).ToList());
            var current = report.Issues.Where(issue => issue.Severity >= DnsAuditSeverity.Warning)
                .GroupBy(Identity.From).ToDictionary(group => group.Key,
                    group => group.OrderByDescending(issue => issue.Severity).First());
            var previous = (previousReport?.Issues ?? []).Where(issue => issue.Severity >= DnsAuditSeverity.Warning)
                .Select(Identity.From).ToHashSet();
            var success = true;
            foreach (var (identity, issue) in current)
            {
                var repeated = previous.Contains(identity);
                var level = LevelFor(issue.Severity, repeated);
                try
                {
                    if (owned.TryGetValue(identity, out var existing))
                    {
                        var incident = existing[0];
                        // Escalate the same incident, preserving acknowledgement and any higher human-set severity.
                        if (string.CompareOrdinal(level, incident.Level) < 0)
                            await client.ChangeSeverityAsync(incident.IncidentId, new ChangeIncidentSeverityRequest
                            {
                                Version = incident.Version, Level = level,
                                Reason = $"Audit run {runId}: {issue.CheckName} remains present in consecutive completed audits. {issue.Severity} now maps to {level}."
                            });
                        continue;
                    }
                    // The same persisted audit run and issue always reuse the same reporting receipt.
                    var reportId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{Source}:{runId}:{identity.Type}:{identity.Domain}:{identity.ServiceId}:{identity.DomainAliasId}")))[..16]);
                    var title = $"{issue.CheckName}: {identity.Domain}";
                    var content = Describe(issue, runId, report.GeneratedAt, settings, repeated);
                    await client.CreateAsync(new CreateIncidentRequest
                    {
                        ReportId = reportId, Title = title.Length > 200 ? title[..200] : title,
                        Content = content.Length > 4000 ? content[..4000] : content,
                        Level = level,
                        OccurredAtUtc = new DateTimeOffset(DateTime.SpecifyKind(report.GeneratedAt, DateTimeKind.Utc)),
                        InvestigateUrl = $"{settings.PublicBaseUrl.TrimEnd('/')}/ServiceAudit",
                        ReferenceUrl = "https://worknote.aiursoft.com/AlertRunbooks/EmployeeCenterServiceAudit.html",
                        Context = new JObject
                        {
                            ["source"] = Source, ["checkType"] = identity.Type.ToString(),
                            ["domain"] = identity.Domain, ["serviceId"] = identity.ServiceId,
                            ["domainAliasId"] = identity.DomainAliasId, ["auditRunId"] = runId,
                            ["evidence"] = new JObject { ["details"] = issue.Details, ["severity"] = issue.Severity.ToString() }
                        }
                    });
                }
                catch (Exception ex)
                {
                    success = false;
                    logger.LogError(ex, "Could not report audit issue {Issue} from run {RunId}", identity, runId);
                }
            }
            foreach (var (identity, incidents) in owned)
            {
                var stillPresent = current.ContainsKey(identity);
                if (!stillPresent && !CanMitigate(identity, report)) continue;
                foreach (var incident in stillPresent ? incidents.Skip(1) : incidents)
                {
                    try
                    {
                        await client.MitigateAsync(incident.IncidentId, new MitigateIncidentRequest
                        {
                            Version = incident.Version,
                            Reason = stillPresent
                                ? $"Audit run {runId}: duplicate of active incident {incidents[0].IncidentId}. The issue remains active there."
                                : IsOutsideScope(identity, report.RecoveryEvidence)
                                    ? $"Audit run {runId}: the target is outside the configured audit scope. This is not evidence of service recovery."
                                    : $"Audit run {runId}: this check is now healthy or the registered target no longer applies."
                        });
                    }
                    catch (Exception ex)
                    {
                        // In particular, a version conflict is left for fresh audit evidence and a fresh query.
                        success = false;
                        logger.LogError(ex, "Could not mitigate audit incident {IncidentId} in run {RunId}", incident.IncidentId, runId);
                    }
                }
            }
            logger.LogInformation("AlertCenter synchronization for audit run {RunId} completed: {FindingCount} findings, {IncidentCount} managed active incidents, success {Success}",
                runId, current.Count, owned.Sum(item => item.Value.Count), success);
            return success;
        }
        catch (Exception ex)
        {
            // A transport/query failure must never reclassify the saved audit as failed or authorize closures.
            logger.LogError(ex, "AlertCenter synchronization failed for completed audit run {RunId}", runId);
            return false;
        }
    }

    private static string LevelFor(DnsAuditSeverity severity, bool repeated) => severity switch
    {
        DnsAuditSeverity.Critical => repeated ? "sev2" : "sev3",
        DnsAuditSeverity.Error => repeated ? "sev3" : "sev4",
        _ => "sev4"
    };

    private static string Describe(DnsAuditIssue issue, long runId, DateTime observedAt, AlertCenterSettings settings, bool repeated)
    {
        var nextSteps = issue.Type switch
        {
            DnsAuditIssueType.ServiceUnavailable => "Both public IPv4 and IPv6 endpoints are required for this audit. If a public A or AAAA address is missing, verify the ingress and its reverse-proxy or FRP routing before publishing DNS. For published addresses, check the reported connection, TLS or HTTP failure. Verify each public endpoint over its own address family before declaring recovery.",
            DnsAuditIssueType.MissingDns => "Compare the running service registration with its authoritative DNS zone. Restore the intended DNS record, or correct the registration if the service has been retired.",
            DnsAuditIssueType.ProxyStatusMismatch or DnsAuditIssueType.MixedProxyStatus => "Compare Cloudflare proxy settings with the intended service registration. Confirm whether this hostname should be proxied, then correct the mismatched record or registration.",
            DnsAuditIssueType.DanglingCname => "Follow the CNAME chain and fix its missing target or cycle. Check that the final hostname resolves to the intended service.",
            DnsAuditIssueType.AddressFamilyMismatch or DnsAuditIssueType.ServerAssignmentMismatch => "Compare the observed DNS addresses with the registered origin or FRP server. Correct the mismatched address or server assignment.",
            DnsAuditIssueType.MissingServerAssignment or DnsAuditIssueType.MissingFrpsServerAssignment or DnsAuditIssueType.UnknownServer => "Identify the actual hosting and FRP servers, then correct their entries in the service registry.",
            DnsAuditIssueType.OfflineServicePublished => "Confirm whether the service is retired or should still run. Reconcile its lifecycle registration and published DNS accordingly.",
            DnsAuditIssueType.DomainAliasRedirectMismatch => "Check the alias configuration, HTTP response and redirect destination against the registered target.",
            DnsAuditIssueType.DuplicateServiceRegistration => "Review the matching service records and reconcile duplicate registrations with the service owner.",
            DnsAuditIssueType.UnknownDns or DnsAuditIssueType.WildcardDnsRecord => "Identify the DNS record owner and intended service. Reconcile the record with the service registry and DNS policy before changing it.",
            _ => "Review the audit evidence and collection coverage, then compare DNS, the service registry and the actual endpoint. An incomplete lookup is not proof of recovery."
        };
        var header = $"Employee Center found {issue.CheckName} for {issue.Domain}.\n" +
            $"Audit classification: {issue.Severity}; incident level: {LevelFor(issue.Severity, repeated)}. " +
            "Critical starts at sev3 and escalates to sev2 on a consecutive finding; Error starts at sev4 and escalates to sev3. Warning stays at sev4.\n" +
            $"Observed (UTC): {observedAt:O}; audit run: {runId}.\n\nEvidence: ";
        var footer = $"\n\nNext steps: {nextSteps}\n" +
            "After correcting the issue, run Audit now in Employee Center. A successful audit with sufficient recovery evidence " +
            "automatically mitigates this incident when the check is healthy or the registered target no longer applies. " +
            "Closing it manually while the issue persists causes a new incident at the next audit.\n" +
            $"Audit and service details: {settings.PublicBaseUrl.TrimEnd('/')}/ServiceAudit";
        var budget = Math.Max(0, 4000 - header.Length - footer.Length);
        var evidence = issue.Details.Length <= budget ? issue.Details : issue.Details[..Math.Max(0, budget - 3)] + "...";
        return header + evidence + footer;
    }

    private async Task<List<IncidentDetails>> LoadActiveAsync()
    {
        var results = new List<IncidentDetails>();
        int? expectedTotal = null;
        for (var page = 1; ; page++)
        {
            var result = await client.QueryAsync(new QueryIncidentsRequest { ActiveOnly = true, Page = page, PageSize = 100 });
            expectedTotal ??= result.TotalCount;
            if (expectedTotal != result.TotalCount || result.Page != page || result.PageSize != 100)
                throw new InvalidOperationException("The active incident listing changed; synchronization will be retried after the next audit.");
            results.AddRange(result.Items);
            if (results.Count >= expectedTotal)
            {
                if (results.Count != expectedTotal || results.Select(item => item.IncidentId).Distinct().Count() != results.Count)
                    throw new InvalidOperationException("The active incident pages overlap or have inconsistent totals.");
                // AlertCenter's ActiveOnly query excludes only resolved incidents and still returns mitigated ones.
                return results.Where(item => !IsClosedStatus(item.Status)).ToList();
            }
            if (result.Items.Count == 0)
                throw new InvalidOperationException("The active incident listing ended before its reported total.");
        }
    }

    private static bool IsClosedStatus(string? status) =>
        string.Equals(status, "mitigated", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "resolved", StringComparison.OrdinalIgnoreCase);

    private static Identity? ReadIdentity(JObject? context)
    {
        if (context?["source"] is not JValue { Type: JTokenType.String } source || source.Value<string>() != Source ||
            context["checkType"] is not JValue { Type: JTokenType.String } checkType ||
            !Enum.TryParse<DnsAuditIssueType>(checkType.Value<string>(), out var type) || !Enum.IsDefined(type) ||
            context["domain"] is not JValue { Type: JTokenType.String } domain) return null;
        if (context["serviceId"]?.Type is not (JTokenType.Integer or JTokenType.Null) ||
            context["domainAliasId"]?.Type is not (JTokenType.Integer or JTokenType.Null)) return null;
        try
        {
            return new Identity(type, DnsAuditAnalyzer.NormalizeDomain(domain.Value<string>() ?? string.Empty),
                context.Value<int?>("serviceId"), context.Value<int?>("domainAliasId"));
        }
        catch (OverflowException) { return null; }
    }

    private static bool IsOutsideScope(Identity identity, DnsAuditInput? input) =>
        input?.Scope != null && (input.Scope.Excludes(identity.Domain) ||
            (!input.Scope.DiscoversDomain(identity.Domain) &&
             !input.Services.Any(service => DnsAuditAnalyzer.NormalizeDomain(service.PrimaryDomain) == identity.Domain) &&
             !(input.DomainAliases ?? []).Any(alias => DnsAuditAnalyzer.NormalizeDomain(alias.Domain) == identity.Domain)));

    private static bool CanMitigate(Identity identity, DnsAuditReport report)
    {
        var input = report.RecoveryEvidence;
        if (input == null) return false;
        if (IsOutsideScope(identity, input)) return true;
        if (identity.ServiceId.HasValue && !input.Services.Any(service => service.Id == identity.ServiceId &&
                DnsAuditAnalyzer.NormalizeDomain(service.PrimaryDomain) == identity.Domain)) return true;
        if (identity.DomainAliasId.HasValue && !(input.DomainAliases ?? []).Any(alias => alias.Id == identity.DomainAliasId &&
                DnsAuditAnalyzer.NormalizeDomain(alias.Domain) == identity.Domain)) return true;
        if (identity.Type == DnsAuditIssueType.ServiceUnavailable)
            return identity.ServiceId.HasValue && input.ServiceAvailabilityResults?.GetValueOrDefault(identity.ServiceId.Value)?.IsHealthy == true;
        if (identity.Type == DnsAuditIssueType.DomainAliasRedirectMismatch &&
            input.DomainAliases?.Any(alias => alias.Id == identity.DomainAliasId && alias.Type == DomainAliasType.HttpRedirect) == true)
            return input.DomainAliasRedirectResults?.GetValueOrDefault(identity.Domain)?.IsMatch == true;
        // Registration itself proves recovery of UnknownDns, even when a managed DNS target cannot be verified.
        if (identity.Type == DnsAuditIssueType.UnknownDns &&
            (input.Services.Any(service => DnsAuditAnalyzer.NormalizeDomain(service.PrimaryDomain) == identity.Domain) ||
             (input.DomainAliases ?? []).Any(alias => DnsAuditAnalyzer.NormalizeDomain(alias.Domain) == identity.Domain))) return true;
        if (report.Issues.Any(issue => DnsAuditAnalyzer.NormalizeDomain(issue.Domain) == identity.Domain &&
                issue.Type is DnsAuditIssueType.PublicDnsLookupFailed or DnsAuditIssueType.ServiceOutsideAuditedZone or
                    DnsAuditIssueType.UnverifiableDnsTarget or DnsAuditIssueType.ManagedDnsOutsideRecordApi)) return false;
        return (input.PubliclyAuditedDomains ?? []).Any(domain => DnsAuditAnalyzer.NormalizeDomain(domain) == identity.Domain) ||
               input.ZoneNames.Any(zone => identity.Domain == DnsAuditAnalyzer.NormalizeDomain(zone) ||
                   identity.Domain.EndsWith("." + DnsAuditAnalyzer.NormalizeDomain(zone), StringComparison.Ordinal));
    }

    private sealed record Identity(DnsAuditIssueType Type, string Domain, int? ServiceId, int? DomainAliasId)
    {
        public static Identity From(DnsAuditIssue issue) => new(issue.Type,
            DnsAuditAnalyzer.NormalizeDomain(issue.Domain), issue.ServiceId, issue.DomainAliasId);
    }
}
