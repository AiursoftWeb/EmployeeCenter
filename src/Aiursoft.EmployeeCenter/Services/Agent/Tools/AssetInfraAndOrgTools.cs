using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.Agent.Tools;

public sealed class SearchAssetsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_assets";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search company physical hardware assets and models by tag, serial number, model, status, or assignee. Requires CanManageAssets permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching asset tag, serial number, brand, model, or assignee name."),
            ["status"] = StringParam("Optional asset status filter."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanManageAssets);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var statusRaw = ReadString(arguments, "status");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.Assets.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(statusRaw) &&
            Enum.TryParse<AssetStatus>(statusRaw, ignoreCase: true, out var status))
        {
            query = query.Where(a => a.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(a =>
                a.AssetTag.Contains(keyword) ||
                (a.SerialNumber != null && a.SerialNumber.Contains(keyword)) ||
                (a.Model != null && (a.Model.Brand.Contains(keyword) || a.Model.ModelName.Contains(keyword))) ||
                (a.Assignee != null && a.Assignee.DisplayName.Contains(keyword)));
        }

        var items = await query
            .OrderByDescending(a => a.UpdatedAt)
            .Take(limit)
            .Select(a => new
            {
                a.Id,
                a.AssetTag,
                a.SerialNumber,
                Status = a.Status.ToString(),
                Category = a.Model != null ? a.Model.Category.Name : null,
                Brand = a.Model != null ? a.Model.Brand : null,
                ModelName = a.Model != null ? a.Model.ModelName : null,
                Assignee = a.Assignee != null ? a.Assignee.DisplayName : null,
                Location = a.Location != null ? a.Location.Name : null,
                CompanyEntity = a.CompanyEntity != null ? a.CompanyEntity.CompanyName : null,
                a.PurchasePrice,
                PurchaseDate = a.PurchaseDate.HasValue ? a.PurchaseDate.Value.ToString("yyyy-MM-dd") : null,
                WarrantyExpireDate = a.WarrantyExpireDate.HasValue ? a.WarrantyExpireDate.Value.ToString("yyyy-MM-dd") : null
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = items.Count,
            Assets = items
        });
    }
}

public sealed class SearchIntangibleAssetsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_intangible_assets";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search company intangible assets (domains, software licenses, certificates, trademarks). Never exposes stored passwords. Requires CanManageAssets permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching asset name, supplier, filing number, or description."),
            ["status"] = StringParam("Optional intangible asset status filter."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanManageAssets);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var statusRaw = ReadString(arguments, "status");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.IntangibleAssets.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(statusRaw) &&
            Enum.TryParse<IntangibleAssetStatus>(statusRaw, ignoreCase: true, out var status))
        {
            query = query.Where(a => a.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(a =>
                a.Name.Contains(keyword) ||
                (a.Supplier != null && a.Supplier.Contains(keyword)) ||
                (a.FilingNumber != null && a.FilingNumber.Contains(keyword)) ||
                (a.Description != null && a.Description.Contains(keyword)));
        }

        // Security red line: never select or expose IntangibleAsset.Password.
        var items = await query
            .OrderByDescending(a => a.UpdatedAt)
            .Take(limit)
            .Select(a => new
            {
                a.Id,
                a.Name,
                Type = a.Type.ToString(),
                Status = a.Status.ToString(),
                a.Supplier,
                a.ManagementUrl,
                a.FilingNumber,
                a.FilingSubject,
                a.IsPublic,
                RegistrationDate = a.RegistrationDate.HasValue ? a.RegistrationDate.Value.ToString("yyyy-MM-dd") : null,
                ExpirationDate = a.ExpirationDate.HasValue ? a.ExpirationDate.Value.ToString("yyyy-MM-dd") : null,
                a.PurchasePrice,
                a.Currency,
                CompanyEntity = a.CompanyEntity != null ? a.CompanyEntity.CompanyName : null,
                Assignee = a.Assignee != null ? a.Assignee.DisplayName : null,
                Description = a.Description
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = items.Count,
            IntangibleAssets = items.Select(a => new
            {
                a.Id,
                a.Name,
                a.Type,
                a.Status,
                a.Supplier,
                a.ManagementUrl,
                a.FilingNumber,
                a.FilingSubject,
                a.IsPublic,
                a.RegistrationDate,
                a.ExpirationDate,
                a.PurchasePrice,
                a.Currency,
                a.CompanyEntity,
                a.Assignee,
                Description = Truncate(a.Description, 400)
            })
        });
    }
}

public sealed class SearchServersAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_servers";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search registered infrastructure servers by hostname, IP address, provider, location, or technical owner. Requires CanViewInfrastructure permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching hostname, IPv4/IPv6, provider, location, or owner."),
            ["includeRetired"] = BooleanParam("Whether to include retired servers (default false)."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanViewInfrastructure);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var includeRetired = ReadBool(arguments, "includeRetired") ?? false;
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.Servers.AsNoTracking();
        if (!includeRetired)
        {
            query = query.Where(s => s.RetiredAt == null);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(s =>
                (s.Hostname != null && s.Hostname.Contains(keyword)) ||
                (s.ServerIp != null && s.ServerIp.Contains(keyword)) ||
                (s.Ipv6Address != null && s.Ipv6Address.Contains(keyword)) ||
                (s.Provider != null && s.Provider.Name.Contains(keyword)) ||
                (s.Location != null && s.Location.Name.Contains(keyword)) ||
                (s.TechnicalOwner != null && s.TechnicalOwner.DisplayName.Contains(keyword)));
        }

        var servers = await query
            .OrderBy(s => s.Hostname)
            .Take(limit)
            .Select(s => new
            {
                s.Id,
                s.Hostname,
                s.ServerIp,
                s.Ipv6Address,
                Provider = s.Provider != null ? s.Provider.Name : null,
                Location = s.Location != null ? s.Location.Name : null,
                CompanyEntity = s.CompanyEntity != null ? s.CompanyEntity.CompanyName : null,
                TechnicalOwner = s.TechnicalOwner != null ? s.TechnicalOwner.DisplayName : null,
                IsRetired = s.RetiredAt != null,
                s.NotesMarkdown
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = servers.Count,
            Servers = servers.Select(s => new
            {
                s.Id,
                s.Hostname,
                s.ServerIp,
                s.Ipv6Address,
                s.Provider,
                s.Location,
                s.CompanyEntity,
                s.TechnicalOwner,
                s.IsRetired,
                Notes = Truncate(s.NotesMarkdown, 500)
            })
        });
    }
}

public sealed class SearchServicesAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_services";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search deployed infrastructure services and their domain aliases by name, domain, server, or status. Requires CanViewInfrastructure permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching service name, primary domain, alias domain, server hostname, or remark."),
            ["includeRetired"] = BooleanParam("Whether to include retired services (default false)."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanViewInfrastructure);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var includeRetired = ReadBool(arguments, "includeRetired") ?? false;
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.Services.AsNoTracking();
        if (!includeRetired)
        {
            query = query.Where(s => s.RetiredAt == null);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(s =>
                (s.Name != null && s.Name.Contains(keyword)) ||
                s.PrimaryDomain.Contains(keyword) ||
                (s.Remark != null && s.Remark.Contains(keyword)) ||
                (s.Server != null && s.Server.Hostname != null && s.Server.Hostname.Contains(keyword)) ||
                s.DomainAliases.Any(a => a.Domain.Contains(keyword)));
        }

        var services = await query
            .OrderBy(s => s.PrimaryDomain)
            .Take(limit)
            .Select(s => new
            {
                s.Id,
                s.Name,
                s.PrimaryDomain,
                Status = s.Status.ToString(),
                Purpose = s.Purpose.ToString(),
                s.Protocols,
                Server = s.Server != null ? s.Server.Hostname : null,
                FrpsServer = s.FrpsServer != null ? s.FrpsServer.Hostname : null,
                s.IsViaFrps,
                s.IsCloudflareProxied,
                s.AuthentikIntegrated,
                s.IsSelfDeveloped,
                DnsProvider = s.DnsProvider != null ? s.DnsProvider.Name : null,
                CompanyEntity = s.CompanyEntity != null ? s.CompanyEntity.CompanyName : null,
                DomainAliases = s.DomainAliases.Select(a => a.Domain).ToList(),
                s.Remark
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = services.Count,
            Services = services.Select(s => new
            {
                s.Id,
                s.Name,
                s.PrimaryDomain,
                s.Status,
                s.Purpose,
                s.Protocols,
                s.Server,
                s.FrpsServer,
                s.IsViaFrps,
                s.IsCloudflareProxied,
                s.AuthentikIntegrated,
                s.IsSelfDeveloped,
                s.DnsProvider,
                s.CompanyEntity,
                s.DomainAliases,
                Remark = Truncate(s.Remark, 300)
            })
        });
    }
}

public sealed class GetServiceAuditIssuesAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_service_audit_issues";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get DNS and service availability audit issues from the latest completed service audit run. Requires CanViewInfrastructure permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["severity"] = StringParam("Optional severity filter (e.g. Error, Warning)."),
            ["domain"] = StringParam("Optional domain substring filter."),
            ["limit"] = IntegerParam("Maximum issues to return (1-50, default 30).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanViewInfrastructure);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var severity = ReadString(arguments, "severity");
        var domain = ReadString(arguments, "domain");
        var limit = ReadLimit(arguments, 30, 50);

        var latestRun = await dbContext.ServiceAuditRuns
            .AsNoTracking()
            .Where(r => r.Status == ServiceAuditRunStatus.Succeeded)
            .OrderByDescending(r => r.CompletedAt ?? r.RequestedAt)
            .ThenByDescending(r => r.Id)
            .Select(r => new { r.Id, r.Status, r.RequestedAt, r.CompletedAt })
            .FirstOrDefaultAsync(cancellationToken);

        if (latestRun is null)
        {
            return JToken.FromObject(new { HasRun = false, Issues = Array.Empty<object>() });
        }

        var query = dbContext.ServiceAuditIssues
            .AsNoTracking()
            .Where(i => i.ServiceAuditRunId == latestRun.Id);

        if (!string.IsNullOrWhiteSpace(severity))
        {
            query = query.Where(i => i.Severity == severity);
        }

        if (!string.IsNullOrWhiteSpace(domain))
        {
            query = query.Where(i => i.Domain.Contains(domain));
        }

        var issues = await query
            .OrderBy(i => i.Severity)
            .ThenBy(i => i.Domain)
            .Take(limit)
            .Select(i => new
            {
                i.Id,
                i.ServiceId,
                i.Domain,
                i.Type,
                i.Severity,
                i.Details,
                ObservedAtUtc = i.ObservedAt.ToString("yyyy-MM-dd HH:mm")
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            HasRun = true,
            RunId = latestRun.Id,
            RunStatus = latestRun.Status.ToString(),
            CompletedAtUtc = latestRun.CompletedAt?.ToString("yyyy-MM-dd HH:mm"),
            IssueCount = issues.Count,
            Issues = issues
        });
    }
}

public sealed class SearchCustomersAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_customers";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search company customer relationships and external partner contacts. Requires CanManageCustomerRelationships permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching customer name, company, job title, email, or remark."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() =>
        Actor.EnsurePermission(AppPermissionNames.CanManageCustomerRelationships);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.CustomerRelationships.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(c =>
                c.Name.Contains(keyword) ||
                (c.JobTitle != null && c.JobTitle.Contains(keyword)) ||
                (c.Email != null && c.Email.Contains(keyword)) ||
                (c.Remark != null && c.Remark.Contains(keyword)) ||
                (c.CompanyEntity != null && c.CompanyEntity.CompanyName.Contains(keyword)));
        }

        var customers = await query
            .OrderByDescending(c => c.UpdateTime)
            .Take(limit)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.JobTitle,
                c.Email,
                c.Phone,
                c.Address,
                c.WeChatId,
                CompanyEntity = c.CompanyEntity != null ? c.CompanyEntity.CompanyName : null,
                c.Remark
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = customers.Count,
            Customers = customers.Select(c => new
            {
                c.Id,
                c.Name,
                c.JobTitle,
                c.Email,
                c.Phone,
                c.Address,
                c.WeChatId,
                c.CompanyEntity,
                Remark = Truncate(c.Remark, 400)
            })
        });
    }
}

public sealed class SearchMarketChannelsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_market_channels";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search company marketing channels, target audiences, and responsible managers. Requires CanManageMarketChannels permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching channel name, target audience, description, or manager."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() =>
        Actor.EnsurePermission(AppPermissionNames.CanManageMarketChannels);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.MarketChannels.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(m =>
                m.Name.Contains(keyword) ||
                m.TargetAudience.Contains(keyword) ||
                (m.Description != null && m.Description.Contains(keyword)) ||
                (m.Manager != null && m.Manager.DisplayName.Contains(keyword)));
        }

        var channels = await query
            .OrderByDescending(m => m.UpdateTime)
            .Take(limit)
            .Select(m => new
            {
                m.Id,
                m.Name,
                Manager = m.Manager != null ? m.Manager.DisplayName : null,
                m.TargetAudience,
                m.Description,
                UpdatedAtUtc = m.UpdateTime.ToString("yyyy-MM-dd")
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = channels.Count,
            MarketChannels = channels.Select(m => new
            {
                m.Id,
                m.Name,
                m.Manager,
                m.TargetAudience,
                m.UpdatedAtUtc,
                Description = Truncate(m.Description, 600)
            })
        });
    }
}

public sealed class ListCompanyEntitiesAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "list_company_entities";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "List full management details of registered legal company entities (registration numbers, addresses, banking info, status). Requires CanManageCompanyEntities permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching company name or entity code.")
        }));

    protected override void EnsureAuthorized() =>
        Actor.EnsurePermission(AppPermissionNames.CanManageCompanyEntities);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var query = dbContext.CompanyEntities.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(e =>
                e.CompanyName.Contains(keyword) ||
                (e.CompanyNameEnglish != null && e.CompanyNameEnglish.Contains(keyword)) ||
                e.EntityCode.Contains(keyword));
        }

        var entities = await query
            .OrderBy(e => e.CompanyName)
            .Take(50)
            .Select(e => new
            {
                e.Id,
                e.CompanyName,
                e.CompanyNameEnglish,
                e.EntityCode,
                e.CINumber,
                e.CompanyType,
                e.RegisteredAddress,
                e.OfficeAddress,
                e.ZipCode,
                e.LegalRepresentative,
                EstablishmentDate = e.EstablishmentDate.HasValue ? e.EstablishmentDate.Value.ToString("yyyy-MM-dd") : null,
                ExpiryDate = e.ExpiryDate.HasValue ? e.ExpiryDate.Value.ToString("yyyy-MM-dd") : null,
                e.RegisteredCapital,
                e.OperationStatus,
                e.BaseCurrency,
                e.CreateLedger,
                e.BankName,
                e.BankAccountName,
                BankAccountMasked = MaskBankAccount(e.BankAccount),
                e.SwiftCode
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = entities.Count,
            CompanyEntities = entities
        });
    }
}

public sealed class SearchEmployeesAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_employees";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search sanitized employee directory entries (display name, email, title, job level, manager, signing entity). Never exposes salary, bank accounts, password hashes, or security stamps. Requires CanReadUsers permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching display name, username, email, title, or job level."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 25).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanReadUsers);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var limit = ReadLimit(arguments, 25, 50);

        var query = dbContext.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(u =>
                u.DisplayName.Contains(keyword) ||
                (u.UserName != null && u.UserName.Contains(keyword)) ||
                (u.Email != null && u.Email.Contains(keyword)) ||
                (u.Title != null && u.Title.Contains(keyword)) ||
                (u.JobLevel != null && u.JobLevel.Contains(keyword)));
        }

        // Security red line: never select BaseSalary, BankAccount*, LegalName, PasswordHash, SecurityStamp, ConcurrencyStamp.
        var users = await query
            .OrderBy(u => u.DisplayName)
            .Take(limit)
            .Select(u => new
            {
                u.DisplayName,
                u.UserName,
                u.Email,
                u.Title,
                u.JobLevel,
                ManagerName = u.Manager != null ? u.Manager.DisplayName : null,
                SigningEntity = u.SigningEntity != null ? u.SigningEntity.CompanyName : null,
                JoinedAtUtc = u.CreationTime.ToString("yyyy-MM-dd")
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = users.Count,
            Employees = users
        });
    }
}

public sealed class GetOrgChartAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_org_chart";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get the company reporting hierarchy (sanitized employee names, titles, job levels, and manager links). Requires CanViewReportLine or CanReadUsers permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["managerName"] = StringParam("Optional manager display name to filter direct reports.")
        }));

    protected override void EnsureAuthorized() =>
        Actor.EnsureAnyPermission(AppPermissionNames.CanViewReportLine, AppPermissionNames.CanReadUsers);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var managerName = ReadString(arguments, "managerName");

        var query = dbContext.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(managerName))
        {
            query = query.Where(u =>
                u.DisplayName.Contains(managerName) ||
                (u.Manager != null && u.Manager.DisplayName.Contains(managerName)));
        }

        var nodes = await query
            .OrderBy(u => u.DisplayName)
            .Take(200)
            .Select(u => new
            {
                u.DisplayName,
                u.Title,
                u.JobLevel,
                ManagerName = u.Manager != null ? u.Manager.DisplayName : null,
                SigningEntity = u.SigningEntity != null ? u.SigningEntity.CompanyName : null
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = nodes.Count,
            Members = nodes
        });
    }
}
