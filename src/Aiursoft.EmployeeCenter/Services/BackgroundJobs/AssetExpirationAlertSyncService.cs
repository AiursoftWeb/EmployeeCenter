using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.AlertCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.DnsAudit;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.BackgroundJobs;

public sealed class AssetExpirationAlertSyncService(
    EmployeeCenterDbContext db,
    IAuditIncidentClient client,
    IAlertCenterSettingsProvider settingsProvider,
    ILogger<AssetExpirationAlertSyncService> logger)
{
    public const string Source = "EmployeeCenter.AssetExpiration";
    public const string IntangibleAssetKind = "IntangibleAsset";
    public const string PasswordKind = "Password";

    private static readonly TimeSpan Sev4Threshold = TimeSpan.FromDays(30);
    private static readonly TimeSpan Sev3Threshold = TimeSpan.FromDays(7);
    private static readonly TimeSpan Sev2Threshold = TimeSpan.FromDays(3);
    private static readonly TimeSpan Sev1Threshold = TimeSpan.FromDays(1);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<bool> SynchronizeAsync(DateTime? nowUtc = null)
    {
        await Gate.WaitAsync();
        try
        {
            var settings = await settingsProvider.GetAsync();
            if (!settings.Enabled) return true;
            settings.Validate();

            var now = NormalizeUtc(nowUtc ?? DateTime.UtcNow);
            var instance = settings.PublicBaseUrl.TrimEnd('/');

            var expiring = await LoadExpiringTargetsAsync(now, instance);
            // Finish all reads before mutations: active-only pagination shrinks when incidents close.
            var active = await LoadActiveAsync(instance);
            var owned = active
                .Select(incident => (Incident: incident, Identity: ReadIdentity(incident.Context)))
                .Where(item => item.Identity != null)
                .GroupBy(item => item.Identity!)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(item => item.Incident)
                        .OrderBy(item => item.ReceivedAtUtc)
                        .ThenBy(item => item.IncidentId)
                        .ToList());

            var currentByIdentity = expiring.ToDictionary(target => target.Identity);
            var success = true;

            foreach (var target in expiring)
            {
                try
                {
                    if (owned.TryGetValue(target.Identity, out var existing))
                    {
                        var incident = existing[0];
                        // Escalate the same incident, preserving acknowledgement and any higher human-set severity.
                        if (string.CompareOrdinal(target.Level, incident.Level) < 0)
                        {
                            await client.ChangeSeverityAsync(incident.IncidentId, new ChangeIncidentSeverityRequest
                            {
                                Version = incident.Version,
                                Level = target.Level,
                                Reason = BuildEscalationReason(target, now)
                            });
                        }

                        continue;
                    }

                    var reportId = ComputeReportId(instance, target.Identity, target.ExpirationUtc);
                    var title = BuildTitle(target, now);
                    var content = BuildContent(target, now);
                    await client.CreateAsync(new CreateIncidentRequest
                    {
                        ReportId = reportId,
                        Title = title.Length > 200 ? title[..200] : title,
                        Content = content.Length > 4000 ? content[..4000] : content,
                        Level = target.Level,
                        OccurredAtUtc = new DateTimeOffset(now),
                        InvestigateUrl = target.InvestigateUrl,
                        Context = new JObject
                        {
                            ["source"] = Source,
                            ["instance"] = instance,
                            ["assetKind"] = target.Identity.AssetKind,
                            ["assetId"] = target.Identity.AssetId.ToString("D"),
                            ["expirationUtc"] = target.ExpirationUtc.ToString("O", CultureInfo.InvariantCulture)
                        }
                    });
                }
                catch (Exception ex)
                {
                    success = false;
                    logger.LogError(ex, "Could not synchronize expiration alert for {AssetKind} {AssetId}",
                        target.Identity.AssetKind, target.Identity.AssetId);
                }
            }

            foreach (var (identity, incidents) in owned)
            {
                var stillExpiring = currentByIdentity.ContainsKey(identity);
                foreach (var incident in stillExpiring ? incidents.Skip(1) : incidents)
                {
                    try
                    {
                        await client.MitigateAsync(incident.IncidentId, new MitigateIncidentRequest
                        {
                            Version = incident.Version,
                            Reason = stillExpiring
                                ? $"Duplicate of active expiration incident {incidents[0].IncidentId}. The expiration alert remains active there."
                                : "This asset is no longer expiring within 30 days (expiration date extended or cleared, asset deactivated, or record deleted)."
                        });
                    }
                    catch (Exception ex)
                    {
                        success = false;
                        logger.LogError(ex, "Could not mitigate expiration incident {IncidentId} for {AssetKind} {AssetId}",
                            incident.IncidentId, identity.AssetKind, identity.AssetId);
                    }
                }
            }

            logger.LogInformation(
                "AlertCenter asset expiration synchronization completed: {ExpiringCount} expiring items, {IncidentCount} managed active incidents, success {Success}",
                expiring.Count, owned.Sum(item => item.Value.Count), success);
            return success;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "AlertCenter asset expiration synchronization failed; the next scheduled run will retry");
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static string? LevelFor(DateTime expirationUtc, DateTime nowUtc)
    {
        var remaining = NormalizeUtc(expirationUtc) - NormalizeUtc(nowUtc);
        if (remaining <= Sev1Threshold) return "sev1";
        if (remaining <= Sev2Threshold) return "sev2";
        if (remaining <= Sev3Threshold) return "sev3";
        if (remaining <= Sev4Threshold) return "sev4";
        return null;
    }

    private async Task<List<ExpiringTarget>> LoadExpiringTargetsAsync(DateTime nowUtc, string instance)
    {
        var cutoff = nowUtc.Add(Sev4Threshold);
        var targets = new List<ExpiringTarget>();

        var intangibleAssets = await db.IntangibleAssets
            .AsNoTracking()
            .Include(a => a.Assignee)
            .Include(a => a.CompanyEntity)
            .Where(a => a.ExpirationDate != null &&
                        a.ExpirationDate <= cutoff &&
                        (a.Status == IntangibleAssetStatus.Active || a.Status == IntangibleAssetStatus.Running))
            .ToListAsync();

        foreach (var asset in intangibleAssets)
        {
            var expirationUtc = NormalizeUtc(asset.ExpirationDate!.Value);
            var level = LevelFor(expirationUtc, nowUtc);
            if (level == null) continue;

            targets.Add(new ExpiringTarget(
                Identity: new Identity(IntangibleAssetKind, asset.Id),
                Name: asset.Name,
                SubType: asset.Type.ToString(),
                OwnerDisplay: asset.Assignee?.DisplayName,
                CompanyDisplay: asset.CompanyEntity?.CompanyName,
                ExpirationUtc: expirationUtc,
                Level: level,
                InvestigateUrl: $"{instance}/IntangibleAssets/Details/{asset.Id:D}"));
        }

        var passwords = await db.Passwords
            .AsNoTracking()
            .Include(p => p.Creator)
            .Where(p => p.ExpirationDate != null && p.ExpirationDate <= cutoff)
            .ToListAsync();

        foreach (var password in passwords)
        {
            var expirationUtc = NormalizeUtc(password.ExpirationDate!.Value);
            var level = LevelFor(expirationUtc, nowUtc);
            if (level == null) continue;

            targets.Add(new ExpiringTarget(
                Identity: new Identity(PasswordKind, password.Id),
                Name: password.Title,
                SubType: "SharedPassword",
                OwnerDisplay: password.Creator?.DisplayName,
                CompanyDisplay: null,
                ExpirationUtc: expirationUtc,
                Level: level,
                InvestigateUrl: $"{instance}/Passwords/Details/{password.Id:D}"));
        }

        return targets;
    }

    private async Task<List<IncidentDetails>> LoadActiveAsync(string instance)
    {
        var results = new List<IncidentDetails>();
        int? expectedTotal = null;
        for (var page = 1; ; page++)
        {
            var result = await client.QueryAsync(new QueryIncidentsRequest
            {
                ActiveOnly = true,
                Page = page,
                PageSize = 100,
                MetadataKey = "source",
                MetadataValue = Source
            });
            expectedTotal ??= result.TotalCount;
            if (expectedTotal != result.TotalCount || result.Page != page || result.PageSize != 100)
            {
                throw new InvalidOperationException("The active expiration incident listing changed during synchronization.");
            }

            results.AddRange(result.Items);
            if (results.Count >= expectedTotal)
            {
                if (results.Count != expectedTotal ||
                    results.Select(item => item.IncidentId).Distinct().Count() != results.Count)
                {
                    throw new InvalidOperationException("The active expiration incident pages overlap or have inconsistent totals.");
                }

                // AlertCenter's ActiveOnly query excludes only resolved incidents and still returns mitigated ones.
                return results
                    .Where(item => !IsClosedStatus(item.Status) &&
                                   string.Equals(item.Context?.Value<string>("source"), Source, StringComparison.Ordinal) &&
                                   string.Equals(item.Context?.Value<string>("instance"), instance, StringComparison.Ordinal))
                    .ToList();
            }

            if (result.Items.Count == 0)
            {
                throw new InvalidOperationException("The active expiration incident listing ended before its reported total.");
            }
        }
    }

    private static string BuildTitle(ExpiringTarget target, DateTime nowUtc)
    {
        var label = target.Identity.AssetKind == PasswordKind ? "Shared credential" : $"Intangible asset ({target.SubType})";
        var expired = target.ExpirationUtc <= nowUtc;
        return expired
            ? $"{label} expired: {target.Name}"
            : $"{label} expiring soon: {target.Name}";
    }

    private static string BuildEscalationReason(ExpiringTarget target, DateTime nowUtc)
    {
        var remaining = target.ExpirationUtc - nowUtc;
        var dateText = target.ExpirationUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (remaining <= TimeSpan.Zero)
        {
            return $"Expiration date ({dateText} UTC) has passed. Escalating incident to {target.Level}.";
        }

        return $"Remaining time before expiration ({dateText} UTC) is {FormatRemaining(remaining)}. Escalating incident to {target.Level}.";
    }

    private static string BuildContent(ExpiringTarget target, DateTime nowUtc)
    {
        var remaining = target.ExpirationUtc - nowUtc;
        var dateText = target.ExpirationUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var statusLine = remaining <= TimeSpan.Zero
            ? $"Status: EXPIRED ({FormatRemaining(-remaining)} ago)."
            : $"Status: Expiring in {FormatRemaining(remaining)}.";

        var sb = new StringBuilder();
        sb.AppendLine($"Asset kind: {target.Identity.AssetKind} ({target.SubType})");
        sb.AppendLine($"Name: {target.Name}");
        sb.AppendLine($"Expiration date (UTC): {dateText}");
        sb.AppendLine(statusLine);
        if (!string.IsNullOrWhiteSpace(target.CompanyDisplay))
        {
            sb.AppendLine($"Company entity: {target.CompanyDisplay}");
        }

        if (!string.IsNullOrWhiteSpace(target.OwnerDisplay))
        {
            sb.AppendLine($"Owner / Assignee: {target.OwnerDisplay}");
        }

        sb.AppendLine();
        sb.AppendLine("Escalation policy: <=30 days -> sev4, <=7 days -> sev3, <=3 days -> sev2, <=1 day or expired -> sev1.");
        sb.AppendLine("Rotate or renew this credential/asset and update its Expiration Date in Employee Center. Once extended beyond 30 days (or cleared/deactivated), this incident will be mitigated automatically.");
        sb.Append($"Details: {target.InvestigateUrl}");
        return sb.ToString();
    }

    private static string FormatRemaining(TimeSpan span)
    {
        if (span.TotalDays >= 1)
        {
            var days = (int)Math.Ceiling(span.TotalDays);
            return days == 1 ? "1 day" : $"{days} days";
        }

        var hours = Math.Max(1, (int)Math.Ceiling(span.TotalHours));
        return hours == 1 ? "1 hour" : $"{hours} hours";
    }

    private static Guid ComputeReportId(string instance, Identity identity, DateTime expirationUtc)
    {
        var raw = FormattableString.Invariant(
            $"{Source}:{instance}:{identity.AssetKind}:{identity.AssetId:D}:{expirationUtc:yyyy-MM-ddTHH:mm:ssZ}");
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(raw))[..16]);
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static bool IsClosedStatus(string? status) =>
        string.Equals(status, "mitigated", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "resolved", StringComparison.OrdinalIgnoreCase);

    private static Identity? ReadIdentity(JObject? context)
    {
        if (context?["source"] is not JValue { Type: JTokenType.String } source || source.Value<string>() != Source ||
            context["assetKind"] is not JValue { Type: JTokenType.String } kind ||
            context["assetId"] is not JValue { Type: JTokenType.String } idValue ||
            !Guid.TryParse(idValue.Value<string>(), out var assetId))
        {
            return null;
        }

        var assetKind = kind.Value<string>();
        if (assetKind is not (IntangibleAssetKind or PasswordKind))
        {
            return null;
        }

        return new Identity(assetKind, assetId);
    }

    private sealed record Identity(string AssetKind, Guid AssetId);

    private sealed record ExpiringTarget(
        Identity Identity,
        string Name,
        string SubType,
        string? OwnerDisplay,
        string? CompanyDisplay,
        DateTime ExpirationUtc,
        string Level,
        string InvestigateUrl);
}
