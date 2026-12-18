using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.Agent.Tools;

public sealed class SearchCompanyPoliciesAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext,
    GlobalSettingsService globalSettingsService) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_company_policies";

    // Strict allowlist of non-sensitive public settings safe for all employees.
    private static readonly string[] PublicSettingKeys =
    [
        SettingsMap.ProjectName,
        SettingsMap.BrandName,
        SettingsMap.BrandHomeUrl,
        SettingsMap.Icp,
        SettingsMap.AnnualLeavePerYear,
        SettingsMap.DefaultPayrollCurrency,
        SettingsMap.ForceProjectAssociation
    ];

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get public company policy information available to all employees: public invoicing/company entity details, reimbursement guidelines, adjusted holidays/workdays, and non-sensitive public workspace settings.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword to filter company entities or holidays."),
            ["year"] = IntegerParam("Optional calendar year for adjusted holidays (defaults to current UTC year).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var year = Math.Clamp(ReadInt(arguments, "year") ?? DateTime.UtcNow.Year, 2000, 2100);

        var publicSettings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in PublicSettingKeys)
        {
            publicSettings[key] = await globalSettingsService.GetSettingValueAsync(key);
        }

        var entityQuery = dbContext.CompanyEntities.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            entityQuery = entityQuery.Where(e =>
                e.CompanyName.Contains(keyword) ||
                (e.CompanyNameEnglish != null && e.CompanyNameEnglish.Contains(keyword)) ||
                e.EntityCode.Contains(keyword));
        }

        var entities = await entityQuery
            .OrderBy(e => e.CompanyName)
            .Take(20)
            .Select(e => new
            {
                e.Id,
                e.CompanyName,
                e.CompanyNameEnglish,
                TaxOrEntityCode = e.EntityCode,
                e.RegisteredAddress,
                e.OfficeAddress,
                e.ZipCode,
                e.BaseCurrency,
                e.OperationStatus,
                e.CreateLedger,
                e.BankName,
                e.BankAccountName
            })
            .ToListAsync(cancellationToken);

        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = yearStart.AddYears(1);
        var holidayQuery = dbContext.AdjustedHolidays
            .AsNoTracking()
            .Where(h => h.Date >= yearStart && h.Date < yearEnd);
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            holidayQuery = holidayQuery.Where(h => h.Reason.Contains(keyword));
        }

        var adjustedHolidays = await holidayQuery
            .OrderBy(h => h.Date)
            .Take(50)
            .Select(h => new
            {
                Date = h.Date.ToString("yyyy-MM-dd"),
                Type = h.Type.ToString(),
                h.Reason
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            PublicSettings = publicSettings,
            InvoiceAndReimbursementGuidance = new[]
            {
                "Prefer electronic invoices (PDF/OFD e-invoices) issued to the official company entity name and tax/entity code.",
                "Eligible reimbursement categories generally include business meals, transportation, communication, and approved equipment; expenses must be genuine and backed by valid invoices.",
                "Retain original electronic invoice files (PDF/OFD) when submitting reimbursement applications."
            },
            CompanyEntities = entities,
            AdjustedHolidaysYear = year,
            AdjustedHolidays = adjustedHolidays
        });
    }
}

public sealed class SearchBlueprintsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_blueprints";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search company blueprints (internal handbooks, technical guides, and documentation) and blueprint folders by keyword or folder name.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["query"] = StringParam("Optional search keyword matching blueprint title, content, or folder name."),
            ["folderId"] = IntegerParam("Optional blueprint folder ID to filter by."),
            ["limit"] = IntegerParam("Maximum number of blueprints to return (1-30, default 15).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var queryText = ReadString(arguments, "query");
        var folderId = ReadInt(arguments, "folderId");
        var limit = ReadLimit(arguments, 15, 30);

        var folders = await dbContext.BlueprintFolders
            .AsNoTracking()
            .OrderBy(f => f.Name)
            .Take(50)
            .Select(f => new { f.Id, f.Name, f.ParentFolderId })
            .ToListAsync(cancellationToken);

        var blueprintQuery = dbContext.Blueprints.AsNoTracking();
        if (folderId.HasValue)
        {
            blueprintQuery = blueprintQuery.Where(b => b.FolderId == folderId.Value);
        }

        if (!string.IsNullOrWhiteSpace(queryText))
        {
            blueprintQuery = blueprintQuery.Where(b =>
                b.Title.Contains(queryText) ||
                b.Content.Contains(queryText) ||
                (b.Folder != null && b.Folder.Name.Contains(queryText)));
        }

        var matches = await blueprintQuery
            .OrderByDescending(b => b.UpdateTime)
            .Take(limit)
            .Select(b => new
            {
                b.Id,
                b.Title,
                b.FolderId,
                FolderName = b.Folder != null ? b.Folder.Name : null,
                Author = b.Author != null ? b.Author.DisplayName : null,
                UpdatedAtUtc = b.UpdateTime.ToString("yyyy-MM-dd"),
                b.Content
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Folders = folders,
            Count = matches.Count,
            Blueprints = matches.Select(b => new
            {
                b.Id,
                b.Title,
                b.FolderId,
                b.FolderName,
                b.Author,
                b.UpdatedAtUtc,
                Url = $"/Blueprint/View/{b.Id}",
                Excerpt = BuildSnippet(b.Content, queryText, 350)
            })
        });
    }
}

public sealed class ReadBlueprintAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "read_blueprint";
    private const int ChunkSize = 6000;

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Read the Markdown content of a specific company blueprint by blueprintId. Supports pagination via character offset for long documents.",
        ObjectSchema(
            new Dictionary<string, JObject>
            {
                ["blueprintId"] = IntegerParam("The ID of the blueprint to read."),
                ["offset"] = IntegerParam("Optional starting character offset (default 0).")
            },
            required: ["blueprintId"]));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var blueprintId = ReadInt(arguments, "blueprintId");
        if (!blueprintId.HasValue)
        {
            return ErrorResult("blueprintId is required.");
        }

        var blueprint = await dbContext.Blueprints
            .AsNoTracking()
            .Where(b => b.Id == blueprintId.Value)
            .Select(b => new
            {
                b.Id,
                b.Title,
                FolderName = b.Folder != null ? b.Folder.Name : null,
                Author = b.Author != null ? b.Author.DisplayName : null,
                UpdatedAtUtc = b.UpdateTime.ToString("yyyy-MM-dd"),
                b.Content
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (blueprint is null)
        {
            return ErrorResult($"Blueprint #{blueprintId.Value} was not found.");
        }

        var fullText = blueprint.Content ?? string.Empty;
        var offset = Math.Clamp(ReadInt(arguments, "offset") ?? 0, 0, fullText.Length);
        var length = Math.Min(ChunkSize, fullText.Length - offset);
        var chunk = fullText.Substring(offset, length);
        var nextOffset = offset + length;

        return JToken.FromObject(new
        {
            blueprint.Id,
            blueprint.Title,
            blueprint.FolderName,
            blueprint.Author,
            blueprint.UpdatedAtUtc,
            Url = $"/Blueprint/View/{blueprint.Id}",
            Offset = offset,
            TotalLength = fullText.Length,
            HasMore = nextOffset < fullText.Length,
            NextOffset = nextOffset < fullText.Length ? (int?)nextOffset : null,
            Content = chunk
        });
    }
}

public sealed class SearchQualificationsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_qualifications";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search active public company business qualifications (licenses, certificates) available for employees to view or apply for watermarked copies.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching qualification name, version, or company entity name."),
            ["companyEntityId"] = IntegerParam("Optional company entity ID filter."),
            ["limit"] = IntegerParam("Maximum records to return (1-50, default 20).")
        }));

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var companyEntityId = ReadInt(arguments, "companyEntityId");
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.BusinessQualifications
            .AsNoTracking()
            .Where(q => q.IsActive);

        if (companyEntityId.HasValue)
        {
            query = query.Where(q => q.CompanyEntityId == companyEntityId.Value);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(q =>
                q.Name.Contains(keyword) ||
                q.Version.Contains(keyword) ||
                (q.CompanyEntity != null && q.CompanyEntity.CompanyName.Contains(keyword)));
        }

        var items = await query
            .OrderByDescending(q => q.CreatedAt)
            .Take(limit)
            .Select(q => new
            {
                q.Id,
                q.Name,
                q.Version,
                q.CompanyEntityId,
                CompanyEntityName = q.CompanyEntity != null ? q.CompanyEntity.CompanyName : null,
                CreatedAtUtc = q.CreatedAt.ToString("yyyy-MM-dd"),
                ApplyUrl = $"/Qualifications/Apply/{q.Id}"
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Count = items.Count,
            Qualifications = items
        });
    }
}
