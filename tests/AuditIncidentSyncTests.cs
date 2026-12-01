using Aiursoft.AiurProtocol.Models;
using Aiursoft.AlertCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Models.DnsAuditViewModels;
using Aiursoft.EmployeeCenter.Services.DnsAudit;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class AuditIncidentSyncTests
{
    [TestMethod]
    public async Task AlertContentAndContextIncludeAllProbeAttemptsAndAddressFamilies()
    {
        var attempt = 0;
        var failed = await ServiceAvailabilityRetryPolicy.ExecuteAsync(
            _ => Task.FromResult(new ServiceAvailabilityResult(false, null,
                $"UTC=2026-11-02T08:42:00Z; attempt-evidence-{++attempt}; stage=TCP; [2606:4700::1111]:443 SocketException/NetworkUnreachable")),
            (_, _) => Task.CompletedTask);
        var dual = ServiceAvailabilityEvaluator.EvaluateDualStack(
            new ServiceAvailabilityResult(true, 200, "HTTP 200"), failed);
        var client = new FakeClient();
        await Synchronizer(client).SynchronizeAsync(579, Report([new DnsAuditIssue
        {
            Type = DnsAuditIssueType.ServiceUnavailable, Severity = DnsAuditSeverity.Critical,
            Domain = "payment.example.com", ServiceId = 1, Details = dual.Details
        }]));

        var alert = client.Created.Single();
        foreach (var text in new[] { "IPv4: Reachable", "IPv6: Unavailable", "attempt-evidence-1",
                     "attempt-evidence-2", "attempt-evidence-3", "NetworkUnreachable", "[2606:4700::1111]:443" })
        {
            Assert.Contains(text, alert.Content!);
            Assert.Contains(text, alert.Context!["evidence"]!["details"]!.Value<string>()!);
        }
        Assert.IsTrue(alert.Content!.Length <= 4000);
        Assert.AreEqual("sev3", alert.Level);
        Assert.AreEqual("https://employee.aiursoft.com/ServiceAudit", alert.InvestigateUrl);
    }

    private static DnsAuditIssue Issue(DnsAuditSeverity severity = DnsAuditSeverity.Critical,
        DnsAuditIssueType type = DnsAuditIssueType.ServiceUnavailable, string domain = "payment.example.com") => new()
    {
        Type = type, Severity = severity, Domain = domain, ServiceId = 1, Details = "Probe evidence."
    };

    private static DnsAuditInput Evidence(bool? healthy = true, bool retired = false, string[]? zones = null) => new(
        zones ?? ["example.com"], 0, [],
        retired ? [] : [new Service { Id = 1, PrimaryDomain = "payment.example.com" }], [],
        new Dictionary<string, IReadOnlyCollection<string>>(),
        ServiceAvailabilityResults: healthy.HasValue
            ? new Dictionary<int, ServiceAvailabilityResult> { [1] = new(healthy.Value, healthy.Value ? 200 : 503, "Probe result") }
            : new Dictionary<int, ServiceAvailabilityResult>());

    private static DnsAuditReport Report(DnsAuditIssue[] issues, DnsAuditInput? evidence = null) => new()
    {
        Issues = issues, RecoveryEvidence = evidence, GeneratedAt = new DateTime(2026, 10, 17, 0, 0, 0, DateTimeKind.Utc)
    };

    private static AuditIncidentSyncService Synchronizer(FakeClient client) =>
        new(client, new TestAlertCenterSettingsProvider(), NullLogger<AuditIncidentSyncService>.Instance);

    private sealed class TestAlertCenterSettingsProvider(bool enabled = true, string key = "test-key") : IAlertCenterSettingsProvider
    {
        public Task<AlertCenterSettings> GetAsync() => Task.FromResult(new AlertCenterSettings
        {
            Enabled = enabled, ApiKey = key
        });
    }

    [TestMethod]
    [DataRow(DnsAuditIssueType.ServiceUnavailable, "public endpoint")]
    [DataRow(DnsAuditIssueType.MissingDns, "authoritative DNS")]
    [DataRow(DnsAuditIssueType.ProxyStatusMismatch, "Cloudflare")]
    public async Task DescriptionExplainsEvidenceActionAndRecovery(DnsAuditIssueType type, string expectedAction)
    {
        var client = new FakeClient();
        await Synchronizer(client).SynchronizeAsync(42, Report([Issue(type: type)]));
        var content = client.Created.Single().Content!;
        Assert.Contains("payment.example.com", content);
        Assert.Contains("Probe evidence.", content);
        Assert.Contains("audit run: 42", content);
        Assert.Contains(expectedAction, content);
        Assert.Contains("automatically mitigates", content);
        Assert.Contains("/ServiceAudit", content);
    }

    [TestMethod]
    public async Task MissingIpv6StartsAtSev3AndRequiresDualStackRecovery()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var ipv4 = new ServiceAvailabilityResult(true, 302, "The public endpoint responded with HTTP 302 (Found).");
        var incomplete = ServiceAvailabilityEvaluator.EvaluateDualStack(ipv4, null);
        var issue = new DnsAuditIssue
        {
            Type = DnsAuditIssueType.ServiceUnavailable, Severity = DnsAuditSeverity.Critical,
            Domain = "payment.example.com", ServiceId = 1, Details = incomplete.Details
        };
        var evidence = Evidence() with
        {
            ServiceAvailabilityResults = new Dictionary<int, ServiceAvailabilityResult> { [1] = incomplete }
        };

        Assert.IsTrue(await sync.SynchronizeAsync(1, Report([issue], evidence)));
        var created = client.Created.Single();
        Assert.AreEqual("sev3", created.Level);
        Assert.AreEqual("Public IPv4/IPv6 endpoint check failed: payment.example.com", created.Title);
        Assert.Contains("IPv4: Reachable.", created.Content!);
        Assert.Contains("IPv6: Unavailable.", created.Content!);
        Assert.Contains("HTTP 302", created.Content!);
        Assert.Contains("Missing public IPv6 endpoint", created.Content!);
        Assert.Contains("AAAA", created.Content!);
        Assert.AreEqual("ServiceUnavailable", created.Context!.Value<string>("checkType"));

        Assert.IsTrue(await sync.SynchronizeAsync(2, Report([issue], evidence)));
        Assert.HasCount(1, client.Created);
        Assert.HasCount(0, client.Mitigated);
        Assert.IsTrue(await sync.SynchronizeAsync(3, Report([], evidence)));
        Assert.HasCount(0, client.Mitigated);

        var recovered = evidence with
        {
            ServiceAvailabilityResults = new Dictionary<int, ServiceAvailabilityResult>
            {
                [1] = ServiceAvailabilityEvaluator.EvaluateDualStack(ipv4,
                    new ServiceAvailabilityResult(true, 200, "HTTP 200."))
            }
        };
        Assert.IsTrue(await sync.SynchronizeAsync(4, Report([], recovered)));
        Assert.HasCount(1, client.Mitigated);
    }

    [TestMethod]
    public async Task LongEvidencePreservesOperatorInstructionsAndAuditLink()
    {
        var client = new FakeClient();
        var issue = new DnsAuditIssue { Type = DnsAuditIssueType.MissingDns, Severity = DnsAuditSeverity.Critical,
            Domain = "payment.example.com", Details = new string('x', 6000) };
        await Synchronizer(client).SynchronizeAsync(42, Report([issue]));
        var content = client.Created.Single().Content!;
        Assert.IsTrue(content.Length <= 4000);
        Assert.Contains("Next steps:", content);
        Assert.EndsWith("/ServiceAudit", content);
        Assert.AreEqual(issue.Details, client.Created.Single().Context!["evidence"]!["details"]!.Value<string>());
    }

    [TestMethod]
    [DataRow(false, "", true)]
    [DataRow(true, "", false)]
    public async Task DisabledOrIncompleteSettingsDoNotCreateIncidents(bool enabled, string key, bool success)
    {
        var client = new FakeClient();
        var sync = new AuditIncidentSyncService(client, new TestAlertCenterSettingsProvider(enabled, key),
            NullLogger<AuditIncidentSyncService>.Instance);
        Assert.AreEqual(success, await sync.SynchronizeAsync(1, Report([Issue()], Evidence(false))));
        Assert.HasCount(0, client.QueriedPages);
        Assert.HasCount(0, client.Created);
        Assert.HasCount(0, client.Mitigated);
    }

    [TestMethod]
    [DataRow("mitigated")]
    [DataRow("resolved")]
    public async Task ReconcilesUnchangedManuallyClosedRecoveredAndRecurringIssues(string inactiveStatus)
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var issue = Issue();
        Assert.IsTrue(await sync.SynchronizeAsync(1, Report([issue], Evidence(false))));
        var first = client.Incidents.Single();
        Assert.IsTrue(await sync.SynchronizeAsync(2, Report([issue], Evidence(false))));
        Assert.HasCount(1, client.Created);
        first.Status = inactiveStatus;
        Assert.IsTrue(await sync.SynchronizeAsync(3, Report([issue], Evidence(false))));
        Assert.HasCount(2, client.Created);
        Assert.AreNotEqual(client.Created[0].ReportId, client.Created[1].ReportId);
        Assert.IsTrue(await sync.SynchronizeAsync(4, Report([], Evidence())));
        Assert.AreEqual("mitigated", client.Incidents[1].Status);
        Assert.HasCount(1, client.Mitigated);
        Assert.Contains("Audit run 4", client.Mitigated[0].Request.Reason);
        Assert.IsTrue(await sync.SynchronizeAsync(5, Report([issue], Evidence(false))));
        Assert.HasCount(3, client.Created);
    }

    [TestMethod]
    public async Task MapsSeverityAndKeepsIdentityIndependentOfDetailsCaseAndSeverity()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        await sync.SynchronizeAsync(1, Report([
            Issue(), Issue(DnsAuditSeverity.Error, domain: "error.example.com"),
            Issue(DnsAuditSeverity.Warning, domain: "warning.example.com"),
            Issue(DnsAuditSeverity.Info, domain: "info.example.com")]));
        CollectionAssert.AreEquivalent(new[] { "sev3", "sev4", "sev4" }, client.Created.Select(item => item.Level).ToArray());
        Assert.AreEqual("EmployeeCenter.ServiceAudit", client.Created[0].Context?.Value<string>("source"));
        Assert.IsTrue(client.Created[0].Context?["evidence"] is JObject);
        await sync.SynchronizeAsync(2, Report([new DnsAuditIssue
        {
            Type = DnsAuditIssueType.ServiceUnavailable, Severity = DnsAuditSeverity.Warning,
            Domain = "PAYMENT.EXAMPLE.COM.", ServiceId = 1, Details = "Changed probe text."
        }]));
        Assert.HasCount(3, client.Created);
    }

    [TestMethod]
    public async Task ReusesReportIdAfterAnUncertainCreateAndDoesNotHideSyncFailure()
    {
        var client = new FakeClient { FailCreates = true };
        var sync = Synchronizer(client);
        var report = Report([Issue()]);
        Assert.IsFalse(await sync.SynchronizeAsync(5, report));
        client.FailCreates = false;
        Assert.IsTrue(await sync.SynchronizeAsync(5, report));
        Assert.AreEqual(client.Created[0].ReportId, client.Created[1].ReportId);
        Assert.AreEqual(client.Created[0].OccurredAtUtc, client.Created[1].OccurredAtUtc);
    }

    [TestMethod]
    [DataRow(null, false, false)]
    [DataRow(false, false, false)]
    [DataRow(true, false, true)]
    [DataRow(null, true, true)]
    public async Task ClosesOnlyConfirmedRecoveryOrRetiredTargets(bool? healthy, bool retired, bool shouldMitigate)
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        await sync.SynchronizeAsync(1, Report([Issue()]));
        Assert.IsTrue(await sync.SynchronizeAsync(2, Report([], Evidence(healthy, retired))));
        Assert.AreEqual(shouldMitigate ? 1 : 0, client.Mitigated.Count);
    }

    [TestMethod]
    [DataRow(DnsAuditIssueType.UnverifiableDnsTarget)]
    [DataRow(DnsAuditIssueType.ManagedDnsOutsideRecordApi)]
    [DataRow(DnsAuditIssueType.PublicDnsLookupFailed)]
    [DataRow(DnsAuditIssueType.ServiceOutsideAuditedZone)]
    public async Task IncompleteDnsEvidenceCannotMitigateAnEarlierMismatch(DnsAuditIssueType uncertainty)
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        await sync.SynchronizeAsync(1, Report([Issue(type: DnsAuditIssueType.ServerAssignmentMismatch)]));
        await sync.SynchronizeAsync(2, Report([Issue(DnsAuditSeverity.Info, uncertainty)], Evidence()));
        Assert.IsEmpty(client.Mitigated);
        await sync.SynchronizeAsync(3, Report([], Evidence(zones: [])));
        Assert.IsEmpty(client.Mitigated);
        await sync.SynchronizeAsync(4, Report([], Evidence()));
        Assert.HasCount(1, client.Mitigated);
    }

    [TestMethod]
    [DataRow(false, DnsAuditIssueType.UnverifiableDnsTarget)]
    [DataRow(true, DnsAuditIssueType.UnverifiableDnsTarget)]
    [DataRow(false, DnsAuditIssueType.ManagedDnsOutsideRecordApi)]
    [DataRow(true, DnsAuditIssueType.PublicDnsLookupFailed)]
    public async Task RegistrationMitigatesUnknownDnsDespiteUnrelatedDnsUncertainty(
        bool registeredAlias, DnsAuditIssueType uncertainty)
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var unknown = new DnsAuditIssue
        {
            Type = DnsAuditIssueType.UnknownDns, Severity = DnsAuditSeverity.Error,
            Domain = "payment.example.com", Details = "No registration."
        };
        await sync.SynchronizeAsync(1, Report([unknown]));
        var evidence = Evidence(null) with
        {
            Services = registeredAlias ? [] : [new Service { Id = 1, PrimaryDomain = "PAYMENT.EXAMPLE.COM." }],
            DomainAliases = registeredAlias
                ? [new DomainAlias { Id = 2, Domain = "PAYMENT.EXAMPLE.COM." }] : []
        };
        await sync.SynchronizeAsync(2, Report([Issue(DnsAuditSeverity.Info, uncertainty)], evidence));
        Assert.HasCount(1, client.Mitigated);
        Assert.AreEqual("mitigated", client.Incidents.Single().Status);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnregisteredDnsIsNotRecoveredByAnUnrelatedRegistration(bool registeredAlias)
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var unknown = new DnsAuditIssue
        {
            Type = DnsAuditIssueType.UnknownDns, Severity = DnsAuditSeverity.Error,
            Domain = "unregistered.example.com", Details = "No registration."
        };
        await sync.SynchronizeAsync(1, Report([unknown]));
        var evidence = Evidence(null) with
        {
            DomainAliases = registeredAlias ? [new DomainAlias { Id = 2, Domain = "other.example.com" }] : []
        };
        await sync.SynchronizeAsync(2, Report([
            Issue(DnsAuditSeverity.Info, DnsAuditIssueType.UnverifiableDnsTarget, unknown.Domain)], evidence));
        Assert.IsEmpty(client.Mitigated);
    }

    [TestMethod]
    public async Task UnknownDnsStillReportedByTheCurrentAuditRemainsActive()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var unknown = new DnsAuditIssue
        {
            Type = DnsAuditIssueType.UnknownDns, Severity = DnsAuditSeverity.Error,
            Domain = "payment.example.com", Details = "No registration."
        };
        await sync.SynchronizeAsync(1, Report([unknown]));
        await sync.SynchronizeAsync(2, Report([unknown], Evidence(null)));
        Assert.IsEmpty(client.Mitigated);
        Assert.HasCount(1, client.Created);
    }

    [TestMethod]
    public async Task HistoricalReportsAndForeignOrMalformedIncidentsCannotAuthorizeClosures()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        await sync.SynchronizeAsync(1, Report([Issue()]));
        client.Incidents.Add(new IncidentDetails { IncidentId = Guid.NewGuid(), Status = "new", Context = new JObject { ["source"] = "Another task" } });
        client.Incidents.Add(new IncidentDetails { IncidentId = Guid.NewGuid(), Status = "new", Context = new JObject { ["source"] = new JObject() } });
        await sync.SynchronizeAsync(2, Report([]));
        Assert.IsEmpty(client.Mitigated);
        await sync.SynchronizeAsync(3, Report([], Evidence()));
        Assert.HasCount(1, client.Mitigated);
        Assert.AreEqual(2, client.Incidents.Count(item => item.Status == "new"));
    }

    [TestMethod]
    public async Task ReadsEveryPageBeforeClosingDuplicatesAndKeepsOneActiveIncident()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        await sync.SynchronizeAsync(1, Report([Issue()]));
        var original = client.Incidents.Single();
        for (var index = 0; index < 100; index++)
            client.Incidents.Add(new IncidentDetails
            {
                IncidentId = Guid.NewGuid(), Version = Guid.NewGuid(), Status = "acked",
                Context = (JObject)original.Context!.DeepClone(), ReceivedAtUtc = original.ReceivedAtUtc.AddMinutes(1)
            });
        client.QueriedPages.Clear();
        client.FailPage = 2;
        Assert.IsFalse(await sync.SynchronizeAsync(2, Report([Issue()])));
        Assert.IsEmpty(client.Mitigated);
        client.FailPage = 0;
        client.QueriedPages.Clear();
        await sync.SynchronizeAsync(2, Report([Issue()]));
        CollectionAssert.AreEqual(new[] { 1, 2 }, client.QueriedPages);
        Assert.AreEqual(100, client.Mitigated.Count);
        Assert.IsTrue(client.Mitigated.All(item => item.Request.Reason.Contains("duplicate")));
        Assert.AreEqual("new", original.Status);
        Assert.AreEqual(1, client.Incidents.Count(item => item.Status is not ("mitigated" or "resolved")));
    }

    [TestMethod]
    public async Task QueryFailureAbortsAllWritesAndResolutionConflictDoesNotForceClose()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        await sync.SynchronizeAsync(1, Report([Issue()]));
        client.FailQueries = true;
        Assert.IsFalse(await sync.SynchronizeAsync(2, Report([], Evidence())));
        Assert.IsEmpty(client.Mitigated);
        client.FailQueries = false;
        client.FailMitigates = true;
        Assert.IsFalse(await sync.SynchronizeAsync(3, Report([], Evidence())));
        Assert.AreEqual("new", client.Incidents.Single().Status);
        Assert.HasCount(1, client.Mitigated);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HttpAliasRecoveryRequiresAConfirmedRedirect(bool matches)
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var issue = new DnsAuditIssue
        {
            Type = DnsAuditIssueType.DomainAliasRedirectMismatch, Severity = DnsAuditSeverity.Critical,
            Domain = "alias.example.com", DomainAliasId = 2, Details = "Unexpected redirect."
        };
        await sync.SynchronizeAsync(1, Report([issue]));
        var evidence = Evidence() with
        {
            DomainAliases = [new DomainAlias { Id = 2, Domain = issue.Domain, Type = DomainAliasType.HttpRedirect }],
            DomainAliasRedirectResults = new Dictionary<string, DomainAliasRedirectResult>
            {
                [issue.Domain] = new(matches, matches ? 302 : null, null, "Redirect observation")
            }
        };
        await sync.SynchronizeAsync(2, Report([], evidence));
        Assert.AreEqual(matches ? 1 : 0, client.Mitigated.Count);
    }

    [TestMethod]
    [DataRow(DnsAuditIssueType.UnknownDns)]
    [DataRow(DnsAuditIssueType.UnknownServer)]
    [DataRow(DnsAuditIssueType.ServiceUnavailable)]
    public async Task FreshScopeExclusionMitigatesExistingFindings(DnsAuditIssueType type)
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        await sync.SynchronizeAsync(1, Report([Issue(type: type)], Evidence(false)));
        await sync.SynchronizeAsync(2, Report([]));
        Assert.IsEmpty(client.Mitigated);
        await sync.SynchronizeAsync(3, Report([], Evidence(null) with
        {
            Scope = new ServiceAuditScope { ExcludedDomains = ["example.com"] }
        }));
        Assert.HasCount(1, client.Mitigated);
        Assert.Contains("outside the configured audit scope", client.Mitigated[0].Request.Reason);
    }

    [TestMethod]
    [DataRow(DnsAuditSeverity.Critical, "sev3", "sev2")]
    [DataRow(DnsAuditSeverity.Error, "sev4", "sev3")]
    [DataRow(DnsAuditSeverity.Warning, "sev4", "sev4")]
    public async Task ConsecutiveFindingsEscalateTheSameIncidentAndRecoveryResets(
        DnsAuditSeverity severity, string firstLevel, string repeatedLevel)
    {
        var client = new FakeClient();
        var report = Report([Issue(severity)], Evidence(false));
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(1, report));
        var incident = client.Incidents.Single();
        Assert.AreEqual(firstLevel, incident.Level);
        incident.Status = "acknowledged";
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(2, report, report));
        Assert.HasCount(1, client.Created);
        Assert.AreEqual(repeatedLevel, incident.Level);
        Assert.AreEqual("acknowledged", incident.Status);
        Assert.HasCount(severity == DnsAuditSeverity.Warning ? 0 : 1, client.SeverityChanges);
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(2, report, report));
        Assert.HasCount(severity == DnsAuditSeverity.Warning ? 0 : 1, client.SeverityChanges);
        var healthy = Report([], Evidence());
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(3, healthy, report));
        Assert.AreEqual("mitigated", incident.Status);
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(4, report, healthy));
        Assert.HasCount(2, client.Created);
        Assert.AreEqual(firstLevel, client.Incidents.Last().Level);
    }

    [TestMethod]
    public async Task OtherFindingsAndSameRunRetriesDoNotConfirmAnIssue()
    {
        var client = new FakeClient();
        var report = Report([Issue()]);
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(1, report));
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(1, report));
        Assert.AreEqual("sev3", client.Incidents.Single().Level);
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(2, report,
            Report([Issue(domain: "different.example.com")])));
        Assert.IsEmpty(client.SeverityChanges);
        // A higher severity assigned by an operator must not be downgraded.
        client.Incidents.Single().Level = "sev1";
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(3, report, report));
        Assert.AreEqual("sev1", client.Incidents.Single().Level);
        Assert.IsEmpty(client.SeverityChanges);
    }

    [TestMethod]
    public async Task SeverityConflictRetainsTheIncidentAndRetriesFromFreshState()
    {
        var client = new FakeClient();
        var report = Report([Issue()]);
        await Synchronizer(client).SynchronizeAsync(1, report);
        client.FailSeverityChanges = true;
        Assert.IsFalse(await Synchronizer(client).SynchronizeAsync(2, report, report));
        Assert.HasCount(1, client.Created);
        Assert.IsEmpty(client.Mitigated);
        Assert.AreEqual("sev3", client.Incidents.Single().Level);
        client.FailSeverityChanges = false;
        Assert.IsTrue(await Synchronizer(client).SynchronizeAsync(2, report, report));
        Assert.AreEqual("sev2", client.Incidents.Single().Level);
        Assert.HasCount(1, client.Created);
    }

    [TestMethod]
    public async Task MitigatedIncidentReturnedByActiveOnlyQueryIsNeverEscalatedOrReMitigated()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var issue = new DnsAuditIssue
        {
            Type = DnsAuditIssueType.DomainAliasRedirectMismatch, Severity = DnsAuditSeverity.Critical,
            Domain = "www.aiursoft.cn", DomainAliasId = 5, Details = "TLS reset."
        };
        var unhealthyEvidence = Evidence() with
        {
            DomainAliases = [new DomainAlias { Id = 5, Domain = "www.aiursoft.cn", Type = DomainAliasType.HttpRedirect }],
            DomainAliasRedirectResults = new Dictionary<string, DomainAliasRedirectResult>
            {
                ["www.aiursoft.cn"] = new(false, null, null, "TLS reset.")
            }
        };
        var healthyEvidence = unhealthyEvidence with
        {
            DomainAliasRedirectResults = new Dictionary<string, DomainAliasRedirectResult>
            {
                ["www.aiursoft.cn"] = new(true, 302, "https://www.aiursoft.com/", "HTTP 302 match.")
            }
        };

        var failingReport = Report([issue], unhealthyEvidence);
        var healthyReport = Report([], healthyEvidence);

        Assert.IsTrue(await sync.SynchronizeAsync(1, failingReport));
        var oldIncident = client.Incidents.Single();
        Assert.AreEqual("sev3", oldIncident.Level);
        Assert.IsTrue(await sync.SynchronizeAsync(2, healthyReport, failingReport));
        Assert.AreEqual("mitigated", oldIncident.Status);
        Assert.HasCount(1, client.Mitigated);

        // Recurrence after mitigation must open a brand-new incident rather than escalating the mitigated one.
        Assert.IsTrue(await sync.SynchronizeAsync(3, failingReport, healthyReport));
        Assert.HasCount(2, client.Incidents);
        var newIncident = client.Incidents[1];
        Assert.AreEqual("new", newIncident.Status);
        Assert.AreEqual("sev3", newIncident.Level);
        Assert.AreEqual("mitigated", oldIncident.Status);
        Assert.AreEqual("sev3", oldIncident.Level);
        Assert.IsEmpty(client.SeverityChanges);

        // Consecutive recurrence escalates only the new active incident, leaving the mitigated one untouched.
        Assert.IsTrue(await sync.SynchronizeAsync(4, failingReport, failingReport));
        Assert.AreEqual("sev2", newIncident.Level);
        Assert.AreEqual("sev3", oldIncident.Level);
        Assert.AreEqual("mitigated", oldIncident.Status);
        Assert.HasCount(1, client.SeverityChanges);
        Assert.AreEqual(newIncident.IncidentId, client.SeverityChanges[0].Id);

        // Recovery mitigates only the new active incident and never re-mitigates the historical one.
        Assert.IsTrue(await sync.SynchronizeAsync(5, healthyReport, failingReport));
        Assert.AreEqual("mitigated", newIncident.Status);
        Assert.HasCount(2, client.Mitigated);
        Assert.AreEqual(newIncident.IncidentId, client.Mitigated[1].Id);
    }

    [TestMethod]
    public async Task MultiPageActiveOnlyQueryWithMitigatedIncidentsValidatesFullTotalBeforeFiltering()
    {
        var client = new FakeClient();
        var sync = Synchronizer(client);
        var issue = Issue();
        Assert.IsTrue(await sync.SynchronizeAsync(1, Report([issue], Evidence(false))));
        var activeIncident = client.Incidents.Single();

        // Add >100 mitigated historical incidents so ActiveOnly pagination spans multiple pages.
        for (var i = 0; i < 105; i++)
        {
            client.Incidents.Add(new IncidentDetails
            {
                IncidentId = Guid.NewGuid(), Version = Guid.NewGuid(), Status = "mitigated",
                Level = "sev3", Context = (JObject)activeIncident.Context!.DeepClone(),
                ReceivedAtUtc = activeIncident.ReceivedAtUtc.AddDays(-1)
            });
        }

        client.QueriedPages.Clear();
        Assert.IsTrue(await sync.SynchronizeAsync(2, Report([], Evidence())));
        CollectionAssert.AreEqual(new[] { 1, 2 }, client.QueriedPages);
        Assert.HasCount(1, client.Mitigated);
        Assert.AreEqual(activeIncident.IncidentId, client.Mitigated[0].Id);
    }

    private sealed class FakeClient : IAuditIncidentClient
    {
        public List<IncidentDetails> Incidents { get; } = [];
        public List<CreateIncidentRequest> Created { get; } = [];
        public List<(Guid Id, MitigateIncidentRequest Request)> Mitigated { get; } = [];
        public List<int> QueriedPages { get; } = [];
        public int FailPage { get; set; }
        public bool FailQueries { get; set; }
        public bool FailCreates { get; set; }
        public bool FailMitigates { get; set; }
        public Task<QueryIncidentsResponse> QueryAsync(QueryIncidentsRequest request)
        {
            if (FailQueries || request.Page == FailPage) throw new HttpRequestException("Query unavailable");
            QueriedPages.Add(request.Page);
            Assert.IsTrue(request.ActiveOnly);
            // Mirror AlertCenter IncidentReportsController.Query: ActiveOnly excludes only resolved incidents.
            var active = Incidents.Where(item => !string.Equals(item.Status, "resolved", StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(new QueryIncidentsResponse
            {
                Code = Code.JobDone, Page = request.Page, PageSize = request.PageSize, TotalCount = active.Count,
                Items = active.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList()
            });
        }
        public Task<CreateIncidentResponse> CreateAsync(CreateIncidentRequest request)
        {
            Created.Add(request);
            if (FailCreates) throw new HttpRequestException("Create outcome unknown");
            var incident = new IncidentDetails
            {
                IncidentId = Guid.NewGuid(), Version = Guid.NewGuid(), Status = "new",
                Level = request.Level, Context = request.Context, ReportId = request.ReportId, ReceivedAtUtc = DateTimeOffset.UtcNow
            };
            Incidents.Add(incident);
            return Task.FromResult(new CreateIncidentResponse { Code = Code.JobDone, IncidentId = incident.IncidentId });
        }
        public List<(Guid Id, ChangeIncidentSeverityRequest Request)> SeverityChanges { get; } = [];
        public bool FailSeverityChanges { get; set; }
        public Task<ChangeIncidentSeverityResponse> ChangeSeverityAsync(Guid incidentId, ChangeIncidentSeverityRequest request)
        {
            if (FailSeverityChanges) throw new InvalidOperationException("Version conflict");
            var incident = Incidents.Single(item => item.IncidentId == incidentId);
            Assert.AreEqual(incident.Version, request.Version);
            SeverityChanges.Add((incidentId, request));
            incident.Level = request.Level;
            incident.Version = Guid.NewGuid();
            return Task.FromResult(new ChangeIncidentSeverityResponse { Code = Code.JobDone, IncidentId = incidentId });
        }
        public Task<MitigateIncidentResponse> MitigateAsync(Guid incidentId, MitigateIncidentRequest request)
        {
            Mitigated.Add((incidentId, request));
            if (FailMitigates) throw new InvalidOperationException("Version conflict");
            var incident = Incidents.Single(item => item.IncidentId == incidentId);
            Assert.AreEqual(incident.Version, request.Version);
            incident.Status = "mitigated";
            return Task.FromResult(new MitigateIncidentResponse { Code = Code.JobDone, IncidentId = incidentId });
        }
    }
}
