using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/qualifications")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class QualificationsApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager,
    QualificationFileService files,
    QualificationLinkService links,
    IAuthorizationService authorizationService,
    ILogger<QualificationsApiController> logger) : ControllerBase
{
    private static readonly HashSet<string> SupportedWatermarkLanguages = new(StringComparer.Ordinal)
    {
        "auto",
        "zh-CN",
        "zh-HK",
        "en-US",
        "hr-HR"
    };

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool includeRetired = false)
    {
        var canManage = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageQualifications)).Succeeded;
        if (includeRetired && !canManage)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = $"Listing retired qualifications requires '{AppPermissionNames.CanManageQualifications}'."
            });
        }

        var query = context.BusinessQualifications
            .AsNoTracking()
            .Include(q => q.CompanyEntity)
            .AsQueryable();

        if (!includeRetired)
        {
            query = query.Where(q => q.IsActive);
        }

        var items = await query
            .OrderByDescending(q => q.CreatedAt)
            .ToListAsync();

        return this.Protocol(new QualificationListResponse
        {
            Code = Code.ResultShown,
            Message = "Qualifications retrieved.",
            Qualifications = items.Select(MapQualification).ToList()
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageQualifications)]
    public async Task<IActionResult> Create([FromBody] CreateQualificationRequest request)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        if (!await context.CompanyEntities.AnyAsync(c => c.Id == request.CompanyEntityId))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Company entity #{request.CompanyEntityId} not found."
            });
        }

        BusinessQualification qualification;
        try
        {
            qualification = await files.PrepareOriginalAsync(
                request.OriginalPath.Trim(),
                userId,
                request.CompanyEntityId,
                request.Name.Trim(),
                request.Version.Trim(),
                HttpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            return this.InvalidInput($"Invalid qualification original image: {ex.Message}");
        }

        try
        {
            context.BusinessQualifications.Add(qualification);
            await context.SaveChangesAsync(HttpContext.RequestAborted);
        }
        catch
        {
            files.DeleteOriginal(qualification);
            throw;
        }

        var loaded = await context.BusinessQualifications
            .AsNoTracking()
            .Include(q => q.CompanyEntity)
            .FirstAsync(q => q.Id == qualification.Id);

        return this.Protocol(new QualificationDetailResponse
        {
            Code = Code.JobDone,
            Message = "Qualification created.",
            Qualification = MapQualification(loaded)
        });
    }

    [HttpPost("{id:int}/retire")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageQualifications)]
    public Task<IActionResult> Retire(int id) => SetActiveAsync(id, false, "Qualification retired.");

    [HttpPost("{id:int}/enable")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageQualifications)]
    public Task<IActionResult> Enable(int id) => SetActiveAsync(id, true, "Qualification enabled.");

    [HttpPost("apply")]
    public async Task<IActionResult> Apply([FromBody] ApplyQualificationRequest request)
    {
        var applicant = await userManager.GetUserAsync(User);
        if (applicant == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var purpose = request.Purpose.Trim();
        var recipient = request.Recipient.Trim();
        if (purpose.Length is < 4 or > 120 || purpose.Contains('\r') || purpose.Contains('\n'))
        {
            return this.InvalidInput("Purpose must be 4-120 single-line characters.");
        }

        if (recipient.Length is < 2 or > 100 || recipient.Contains('\r') || recipient.Contains('\n'))
        {
            return this.InvalidInput("Recipient must be 2-100 single-line characters.");
        }

        var language = string.IsNullOrWhiteSpace(request.WatermarkLanguage)
            ? "auto"
            : request.WatermarkLanguage.Trim();
        if (!SupportedWatermarkLanguages.Contains(language))
        {
            return this.InvalidInput($"Unsupported watermark language '{language}'. Supported values: {string.Join(", ", SupportedWatermarkLanguages)}.");
        }

        var qualification = await context.BusinessQualifications
            .AsNoTracking()
            .Include(q => q.CompanyEntity)
            .FirstOrDefaultAsync(q => q.Id == request.QualificationId && q.IsActive);
        if (qualification == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Active qualification #{request.QualificationId} not found."
            });
        }

        var applicantName = string.IsNullOrWhiteSpace(applicant.LegalName)
            ? applicant.DisplayName
            : applicant.LegalName.Trim();

        QualificationDownload record;
        try
        {
            record = await files.GenerateAsync(
                qualification,
                applicant,
                applicantName,
                purpose,
                recipient,
                language,
                HttpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Failed to watermark qualification {QualificationId}", qualification.Id);
            return this.InvalidInput($"Unable to generate watermarked qualification: {ex.Message}");
        }

        try
        {
            context.QualificationDownloads.Add(record);
            await context.SaveChangesAsync(HttpContext.RequestAborted);
        }
        catch
        {
            files.DeleteCopy(record);
            throw;
        }

        return this.Protocol(new QualificationDownloadDetailResponse
        {
            Code = Code.JobDone,
            Message = "Watermarked qualification generated.",
            Record = MapDownload(record, qualification.IsActive),
            LinkIssues = []
        });
    }

    [HttpGet("records")]
    public async Task<IActionResult> ListRecords(
        [FromQuery] bool all = false,
        [FromQuery] string? query = null,
        [FromQuery] int page = 1)
    {
        const int pageSize = 25;
        page = Math.Clamp(page, 1, 10000);
        query = query?.Trim();
        if (query is { Length: > 120 })
        {
            return this.InvalidInput("Query length must not exceed 120 characters.");
        }

        var canManage = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageQualifications)).Succeeded;
        if (all && !canManage)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = $"Viewing all issuance records requires '{AppPermissionNames.CanManageQualifications}'."
            });
        }

        IQueryable<QualificationDownload> records = context.QualificationDownloads
            .AsNoTracking()
            .Include(d => d.BusinessQualification);

        if (!all)
        {
            var userId = userManager.GetUserId(User);
            records = records.Where(d => d.ApplicantId == userId);
        }

        if (!string.IsNullOrEmpty(query))
        {
            records = Guid.TryParse(query, out var trace)
                ? records.Where(d => d.Id == trace)
                : records.Where(d =>
                    d.ApplicantName.Contains(query) ||
                    d.Purpose.Contains(query) ||
                    d.Recipient.Contains(query));
        }

        var items = await records
            .OrderByDescending(d => d.CreatedAt)
            .ThenBy(d => d.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize + 1)
            .ToListAsync();

        return this.Protocol(new QualificationDownloadListResponse
        {
            Code = Code.ResultShown,
            Message = "Qualification issuance records retrieved.",
            Page = page,
            HasNextPage = items.Count > pageSize,
            Records = items.Take(pageSize).Select(r => MapDownload(r, r.BusinessQualification.IsActive)).ToList()
        });
    }

    [HttpGet("records/{id:guid}")]
    public async Task<IActionResult> GetRecord(Guid id)
    {
        var canManage = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageQualifications)).Succeeded;
        var query = context.QualificationDownloads
            .AsNoTracking()
            .Include(d => d.BusinessQualification)
            .Where(d => d.Id == id);
        if (!canManage)
        {
            var userId = userManager.GetUserId(User);
            query = query.Where(d => d.ApplicantId == userId);
        }

        var record = await query.FirstOrDefaultAsync();
        if (record == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Qualification record '{id}' not found." });
        }

        List<QualificationLinkIssueDto> issues = [];
        if (canManage)
        {
            issues = await context.QualificationLinkIssues
                .AsNoTracking()
                .Where(i => i.QualificationDownloadId == id)
                .OrderByDescending(i => i.IssuedAt)
                .Take(100)
                .Select(i => new QualificationLinkIssueDto
                {
                    Id = i.Id,
                    IssuedToId = i.IssuedToId,
                    IssuedToName = i.IssuedToName,
                    IssuedAt = i.IssuedAt
                })
                .ToListAsync();
        }

        return this.Protocol(new QualificationDownloadDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Qualification issuance record retrieved.",
            Record = MapDownload(record, record.BusinessQualification.IsActive),
            LinkIssues = issues
        });
    }

    [HttpPost("records/{id:guid}/download-link")]
    public async Task<IActionResult> IssueDownloadLink(Guid id)
    {
        var url = await links.IssueAsync(id, User, HttpContext, HttpContext.RequestAborted);
        if (url == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Qualification record '{id}' not found or not accessible." });
        }

        return this.Protocol(new QualificationDownloadLinkResponse
        {
            Code = Code.JobDone,
            Message = "Signed download link issued.",
            RecordId = id,
            DownloadUrl = url,
            ExpiresInMinutes = 60
        });
    }

    [HttpPost("detect")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageQualifications)]
    public async Task<IActionResult> Detect([FromBody] DetectQualificationRequest request)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        Guid? trace;
        try
        {
            trace = files.Detect(request.ImagePath.Trim(), userId);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            return this.InvalidInput($"Invalid detection image: {ex.Message}");
        }

        QualificationDownload? matched = null;
        if (trace.HasValue)
        {
            matched = await context.QualificationDownloads
                .AsNoTracking()
                .Include(d => d.BusinessQualification)
                .FirstOrDefaultAsync(d => d.Id == trace.Value);
        }

        return this.Protocol(new QualificationDetectResponse
        {
            Code = Code.ResultShown,
            Message = matched != null
                ? "A tracking ID matches an issuance record."
                : "No verifiable issuance record was found.",
            Detected = matched != null,
            TraceId = trace,
            MatchedRecord = matched == null ? null : MapDownload(matched, matched.BusinessQualification.IsActive)
        });
    }

    private async Task<IActionResult> SetActiveAsync(int id, bool isActive, string message)
    {
        var qualification = await context.BusinessQualifications
            .Include(q => q.CompanyEntity)
            .FirstOrDefaultAsync(q => q.Id == id);
        if (qualification == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Qualification #{id} not found." });
        }

        qualification.IsActive = isActive;
        await context.SaveChangesAsync();

        return this.Protocol(new QualificationDetailResponse
        {
            Code = Code.JobDone,
            Message = message,
            Qualification = MapQualification(qualification)
        });
    }

    private static BusinessQualificationDto MapQualification(BusinessQualification q) => new()
    {
        Id = q.Id,
        CompanyEntityId = q.CompanyEntityId,
        CompanyName = q.CompanyEntity.CompanyName,
        Name = q.Name,
        Version = q.Version,
        OriginalSha256 = q.OriginalSha256,
        CreatedById = q.CreatedById,
        CreatedAt = q.CreatedAt,
        IsActive = q.IsActive
    };

    private static QualificationDownloadDto MapDownload(QualificationDownload d, bool isActive) => new()
    {
        Id = d.Id,
        BusinessQualificationId = d.BusinessQualificationId,
        QualificationName = d.QualificationName,
        CompanyName = d.CompanyName,
        Version = d.Version,
        ApplicantId = d.ApplicantId,
        ApplicantName = d.ApplicantName,
        Purpose = d.Purpose,
        Recipient = d.Recipient,
        OriginalSha256 = d.OriginalSha256,
        GeneratedSha256 = d.GeneratedSha256,
        ArchiveSha256 = d.ArchiveSha256,
        LinkIssuedCount = d.LinkIssuedCount,
        LastLinkIssuedAt = d.LastLinkIssuedAt,
        CreatedAt = d.CreatedAt,
        QualificationIsActive = isActive
    };
}
