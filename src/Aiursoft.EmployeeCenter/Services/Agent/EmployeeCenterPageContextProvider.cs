using System.Globalization;
using System.Text;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Agent;

public sealed record EmployeeCenterPageContext(
    string NormalizedPath,
    string AreaLabel,
    string? EntitySummary);

/// <summary>
/// Resolves untrusted client-supplied page paths into sanitized orientation metadata.
/// Before loading any database entity referenced by a path, this provider enforces the exact
/// RBAC and row-level read permissions of the authenticated actor.
/// </summary>
public sealed class EmployeeCenterPageContextProvider(EmployeeCenterDbContext dbContext)
{
    public static string? NormalizePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.Any(char.IsControl))
        {
            return null;
        }

        var queryIndex = trimmed.IndexOfAny(['?', '#']);
        if (queryIndex >= 0)
        {
            trimmed = trimmed[..queryIndex];
        }

        if (!trimmed.StartsWith('/') || trimmed.Length > 256)
        {
            return null;
        }

        return trimmed.TrimEnd('/') is { Length: > 0 } normalized ? normalized : "/";
    }

    public async Task<EmployeeCenterPageContext?> ResolveAsync(
        EmployeeCenterAgentActor actor,
        string? rawPath,
        CancellationToken cancellationToken = default)
    {
        var path = NormalizePath(rawPath);
        if (path is null)
        {
            return null;
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return new EmployeeCenterPageContext("/", "Home / Dashboard", null);
        }

        var controller = segments[0];
        var action = segments.Length > 1 ? segments[1] : "Index";
        var idSegment = segments.Length > 2 ? segments[2] : null;

        if (controller.Equals("Blueprint", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out var blueprintId))
            {
                var blueprint = await dbContext.Blueprints
                    .AsNoTracking()
                    .Where(b => b.Id == blueprintId)
                    .Select(b => new { b.Id, b.Title, FolderName = b.Folder != null ? b.Folder.Name : null })
                    .FirstOrDefaultAsync(cancellationToken);
                if (blueprint is not null)
                {
                    return new EmployeeCenterPageContext(
                        path,
                        "Blueprints",
                        $"Viewing Blueprint #{blueprint.Id}: \"{blueprint.Title}\"" +
                        (blueprint.FolderName != null ? $" (Folder: {blueprint.FolderName})" : string.Empty));
                }
            }

            return new EmployeeCenterPageContext(path, "Blueprints", null);
        }

        if (controller.Equals("Audio", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out var audioId))
            {
                var isAudioManager = actor.HasPermission(AppPermissionNames.CanManageAudio);
                var query = dbContext.Audios.AsNoTracking().Where(a => a.Id == audioId);
                if (!isAudioManager)
                {
                    query = query.Where(a =>
                        a.OwnerId == actor.UserId ||
                        a.AudioShares.Any(s =>
                            s.SharedWithUserId == actor.UserId ||
                            (s.SharedWithRoleId != null && actor.RoleIds.Contains(s.SharedWithRoleId))));
                }

                var audio = await query
                    .Select(a => new { a.Id, a.Name, a.CreateTime })
                    .FirstOrDefaultAsync(cancellationToken);
                if (audio is not null)
                {
                    return new EmployeeCenterPageContext(
                        path,
                        "Meeting Recordings & Minutes",
                        $"Viewing Audio #{audio.Id}: \"{audio.Name}\" (Created {audio.CreateTime:yyyy-MM-dd})");
                }
            }

            return new EmployeeCenterPageContext(path, "Meeting Recordings & Minutes", null);
        }

        if (controller.Equals("Ledger", StringComparison.OrdinalIgnoreCase))
        {
            if (actor.HasPermission(AppPermissionNames.CanManageLedger) &&
                int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out var entityOrTxId))
            {
                if (action.Equals("Dashboard", StringComparison.OrdinalIgnoreCase) ||
                    action.Equals("Accounts", StringComparison.OrdinalIgnoreCase) ||
                    action.Equals("Transactions", StringComparison.OrdinalIgnoreCase))
                {
                    var entity = await dbContext.CompanyEntities
                        .AsNoTracking()
                        .Where(e => e.Id == entityOrTxId)
                        .Select(e => new { e.Id, e.CompanyName, e.BaseCurrency })
                        .FirstOrDefaultAsync(cancellationToken);
                    if (entity is not null)
                    {
                        return new EmployeeCenterPageContext(
                            path,
                            "Finance Ledger",
                            $"Viewing Ledger for Company Entity #{entity.Id}: \"{entity.CompanyName}\" (Base Currency: {entity.BaseCurrency})");
                    }
                }
            }

            return new EmployeeCenterPageContext(path, "Finance Ledger", null);
        }

        if (controller.Equals("ManageContract", StringComparison.OrdinalIgnoreCase) ||
            controller.Equals("Contract", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out var contractId) &&
                actor.HasPermission(AppPermissionNames.CanViewContractHistory))
            {
                var contract = await dbContext.Contracts
                    .AsNoTracking()
                    .Where(c => c.Id == contractId)
                    .Select(c => new { c.Id, c.Name, c.Status })
                    .FirstOrDefaultAsync(cancellationToken);
                if (contract is not null)
                {
                    return new EmployeeCenterPageContext(
                        path,
                        "Contracts",
                        $"Viewing Contract #{contract.Id}: \"{contract.Name}\" (Status: {contract.Status})");
                }
            }

            return new EmployeeCenterPageContext(path, "Contracts", null);
        }

        if (controller.Equals("Servers", StringComparison.OrdinalIgnoreCase))
        {
            if (actor.HasPermission(AppPermissionNames.CanViewInfrastructure) &&
                int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serverId))
            {
                var server = await dbContext.Servers
                    .AsNoTracking()
                    .Where(s => s.Id == serverId)
                    .Select(s => new { s.Id, s.Hostname, s.ServerIp })
                    .FirstOrDefaultAsync(cancellationToken);
                if (server is not null)
                {
                    return new EmployeeCenterPageContext(
                        path,
                        "Infrastructure - Servers",
                        $"Viewing Server #{server.Id}: {server.Hostname ?? server.ServerIp ?? "Unnamed"}");
                }
            }

            return new EmployeeCenterPageContext(path, "Infrastructure - Servers", null);
        }

        if (controller.Equals("Services", StringComparison.OrdinalIgnoreCase))
        {
            if (actor.HasPermission(AppPermissionNames.CanViewInfrastructure) &&
                int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serviceId))
            {
                var service = await dbContext.Services
                    .AsNoTracking()
                    .Where(s => s.Id == serviceId)
                    .Select(s => new { s.Id, s.Name, s.PrimaryDomain, s.Status })
                    .FirstOrDefaultAsync(cancellationToken);
                if (service is not null)
                {
                    return new EmployeeCenterPageContext(
                        path,
                        "Infrastructure - Services",
                        $"Viewing Service #{service.Id}: {service.Name ?? service.PrimaryDomain} ({service.PrimaryDomain}, {service.Status})");
                }
            }

            return new EmployeeCenterPageContext(path, "Infrastructure - Services", null);
        }

        var area = controller.ToLowerInvariant() switch
        {
            "payroll" => "My Payrolls",
            "managepayroll" => "Payroll Management",
            "leave" => "Leave Management",
            "reimbursement" => "Reimbursements",
            "weeklyreport" => "Weekly Reports",
            "onboarding" or "manageonboarding" => "Onboarding",
            "myassets" => "My Assets",
            "assets" => "Asset Management",
            "intangibleassets" or "companyintangibleassets" => "Intangible Assets",
            "companyentity" => "Company Entities",
            "qualifications" or "managequalifications" => "Business Qualifications",
            "customerrelationships" => "Customer Relationships",
            "marketchannels" => "Market Channels",
            "reportline" => "Organization & Reporting Line",
            "users" => "Users Directory",
            _ => "EmployeeCenter"
        };

        return new EmployeeCenterPageContext(path, area, null);
    }

    public static string FormatForPrompt(EmployeeCenterPageContext context)
    {
        var sb = new StringBuilder();
        sb.Append("Path: ").Append(context.NormalizedPath).Append('\n');
        sb.Append("Area: ").Append(context.AreaLabel);
        if (!string.IsNullOrWhiteSpace(context.EntitySummary))
        {
            sb.Append('\n').Append("Verified Entity: ").Append(context.EntitySummary);
        }

        return sb.ToString();
    }
}
