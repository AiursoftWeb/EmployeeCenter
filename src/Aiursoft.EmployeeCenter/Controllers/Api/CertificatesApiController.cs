using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CertificateViewModels;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/certificates")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class CertificatesApiController(
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    CertificateLocalizationService certificateLocalizationService,
    IOptions<AppSettings> appSettings) : ControllerBase
{
    [HttpGet("cultures")]
    public IActionResult ListCultures()
    {
        var cultures = CertificateLocalizationService.SupportedCultures
            .Select(kv => new CertificateCultureDto
            {
                Code = kv.Key,
                DisplayName = kv.Value
            })
            .ToList();

        return this.Protocol(new CertificateCulturesResponse
        {
            Code = Code.ResultShown,
            Message = "Supported certificate cultures retrieved.",
            Cultures = cultures
        });
    }

    [HttpPost("generate")]
    public async Task<IActionResult> Generate([FromBody] GenerateCertificateRequest request)
    {
        if (!Enum.TryParse<CertificateType>(request.Type.Trim(), ignoreCase: true, out var certType))
        {
            return this.InvalidInput($"Invalid certificate type '{request.Type}'. Valid values: {string.Join(", ", Enum.GetNames<CertificateType>())}.");
        }

        User? targetUser;
        if (string.IsNullOrWhiteSpace(request.UserId))
        {
            var canSelf = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanPrintSelfCertificates)).Succeeded;
            if (!canSelf)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.Unauthorized,
                    Message = $"Generating your own certificate requires '{AppPermissionNames.CanPrintSelfCertificates}'."
                });
            }

            var currentUserId = userManager.GetUserId(User);
            targetUser = await userManager.Users
                .AsNoTracking()
                .Include(u => u.SigningEntity)
                .FirstOrDefaultAsync(u => u.Id == currentUserId);
        }
        else
        {
            var canPrintAny = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanPrintCertificates)).Succeeded;
            if (!canPrintAny)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.Unauthorized,
                    Message = $"Generating certificates for other employees requires '{AppPermissionNames.CanPrintCertificates}'."
                });
            }

            var targetId = request.UserId.Trim();
            targetUser = await userManager.Users
                .AsNoTracking()
                .Include(u => u.SigningEntity)
                .FirstOrDefaultAsync(u => u.Id == targetId);
        }

        if (targetUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Target user not found." });
        }

        var normalizedCulture = CertificateLocalizationService.NormalizeCulture(request.Language);
        var companyName = targetUser.SigningEntity?.CompanyName ?? appSettings.Value.CompanyName;
        var companyNameEnglish = targetUser.SigningEntity?.CompanyNameEnglish;

        var content = certificateLocalizationService.BuildCertificate(
            certType,
            normalizedCulture,
            targetUser,
            companyName,
            companyNameEnglish,
            DateTime.UtcNow);

        return this.Protocol(new CertificateResponse
        {
            Code = Code.ResultShown,
            Message = "Certificate generated.",
            Type = certType.ToString(),
            NormalizedLanguage = normalizedCulture,
            Direction = string.Equals(normalizedCulture, "ar-SA", StringComparison.OrdinalIgnoreCase) ? "rtl" : "ltr",
            TargetUserId = targetUser.Id,
            TargetUserDisplayName = targetUser.DisplayName,
            Title = content.Title,
            Paragraph1Html = content.Paragraph1Html,
            Paragraph2Html = content.Paragraph2Html,
            DisplayedCompanyName = content.DisplayedCompanyName,
            FormattedIssueDate = content.FormattedIssueDate
        });
    }
}
