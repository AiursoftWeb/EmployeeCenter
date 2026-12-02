using System.Security.Claims;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/files")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class FilesApiController(
    StorageService storage,
    IAuthorizationService authorizationService) : ControllerBase
{
    private sealed record UploadPurposeSpec(
        string CanonicalName,
        Func<string, string> SubfolderFactory,
        bool IsVault,
        int MaxSizeInMb,
        string? AllowedExtensions,
        string? RequiredPolicy);

    private static readonly Dictionary<string, UploadPurposeSpec> PurposeSpecs =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["avatar"] = new(
                "avatar",
                _ => "avatar",
                IsVault: false,
                MaxSizeInMb: 10,
                AllowedExtensions: "png bmp jpg",
                RequiredPolicy: null),
            ["markdown-image"] = new(
                "markdown-image",
                _ => $"markdown-images/{Guid.NewGuid():N}",
                IsVault: false,
                MaxSizeInMb: 10,
                AllowedExtensions: "bmp gif jpeg jpg png webp",
                RequiredPolicy: null),
            ["reimbursement"] = new(
                "reimbursement",
                _ => "reimbursement",
                IsVault: true,
                MaxSizeInMb: 20,
                AllowedExtensions: "pdf docx jpg jpeg png zip rar 7z",
                RequiredPolicy: AppPermissionNames.CanSubmitReimbursement),
            ["ledger-invoice"] = new(
                "ledger-invoice",
                _ => "ledger-invoices",
                IsVault: true,
                MaxSizeInMb: 10,
                AllowedExtensions: "jpg jpeg png pdf",
                RequiredPolicy: AppPermissionNames.CanManageLedger),
            ["ledger-mt103"] = new(
                "ledger-mt103",
                _ => "ledger-mt103",
                IsVault: true,
                MaxSizeInMb: 10,
                AllowedExtensions: "jpg jpeg png pdf",
                RequiredPolicy: AppPermissionNames.CanManageLedger),
            ["ledger-voucher"] = new(
                "ledger-voucher",
                _ => "ledger-vouchers",
                IsVault: true,
                MaxSizeInMb: 10,
                AllowedExtensions: "jpg jpeg png pdf",
                RequiredPolicy: AppPermissionNames.CanManageLedger),
            ["contract"] = new(
                "contract",
                _ => "contract",
                IsVault: true,
                MaxSizeInMb: 20,
                AllowedExtensions: "pdf jpg png docx zip",
                RequiredPolicy: AppPermissionNames.CanCreateContract),
            ["collection"] = new(
                "collection",
                _ => "collection-record",
                IsVault: true,
                MaxSizeInMb: 20,
                AllowedExtensions: "pdf docx doc jpg jpeg png zip rar",
                RequiredPolicy: AppPermissionNames.CanManageCollectionChannels),
            ["asset-invoice"] = new(
                "asset-invoice",
                _ => "asset-invoices",
                IsVault: true,
                MaxSizeInMb: 10,
                AllowedExtensions: "pdf jpg png",
                RequiredPolicy: AppPermissionNames.CanManageAssets),
            ["intangible-invoice"] = new(
                "intangible-invoice",
                _ => "intangible-asset-invoices",
                IsVault: true,
                MaxSizeInMb: 10,
                AllowedExtensions: "pdf jpg png",
                RequiredPolicy: AppPermissionNames.CanManageAssets),
            ["intangible-certificate"] = new(
                "intangible-certificate",
                _ => "intangible-asset-certificates",
                IsVault: true,
                MaxSizeInMb: 10,
                AllowedExtensions: "pdf jpg png",
                RequiredPolicy: AppPermissionNames.CanManageAssets),
            ["intangible-trademark"] = new(
                "intangible-trademark",
                _ => "intangible-assets/trademark-images",
                IsVault: false,
                MaxSizeInMb: 10,
                AllowedExtensions: "jpg png",
                RequiredPolicy: AppPermissionNames.CanManageAssets),
            ["company-file"] = new(
                "company-file",
                _ => "companyfiles",
                IsVault: false,
                MaxSizeInMb: 10,
                AllowedExtensions: "jpg png svg",
                RequiredPolicy: AppPermissionNames.CanManageCompanyEntities),
            ["company-cert"] = new(
                "company-cert",
                _ => "company-certs",
                IsVault: true,
                MaxSizeInMb: 10,
                AllowedExtensions: "jpg png pdf",
                RequiredPolicy: AppPermissionNames.CanManageCompanyEntities),
            ["qualification"] = new(
                "qualification",
                userId => QualificationFileService.UploadSubfolder(userId, detection: false, unique: true),
                IsVault: true,
                MaxSizeInMb: 20,
                AllowedExtensions: "png jpg jpeg",
                RequiredPolicy: AppPermissionNames.CanManageQualifications),
            ["qualification-detection"] = new(
                "qualification-detection",
                userId => QualificationFileService.UploadSubfolder(userId, detection: true, unique: true),
                IsVault: true,
                MaxSizeInMb: 20,
                AllowedExtensions: "png jpg jpeg",
                RequiredPolicy: AppPermissionNames.CanManageQualifications),
            ["password-attachment"] = new(
                "password-attachment",
                _ => "password-attachments",
                IsVault: true,
                MaxSizeInMb: 20,
                AllowedExtensions: null,
                RequiredPolicy: AppPermissionNames.CanAddGlobalPassword),
            ["project-logo"] = new(
                "project-logo",
                _ => "project-logo",
                IsVault: false,
                MaxSizeInMb: 5,
                AllowedExtensions: "jpg png svg",
                RequiredPolicy: AppPermissionNames.CanManageGlobalSettings),
            ["audio"] = new(
                "audio",
                _ => "audio",
                IsVault: true,
                MaxSizeInMb: 200,
                AllowedExtensions: "mp3 wav m4a ogg flac aac webm amr mp4 mov mkv avi",
                RequiredPolicy: AppPermissionNames.CanManageAudio)
        };

    [HttpPost("upload-grant")]
    public async Task<IActionResult> CreateUploadGrant([FromBody] FileUploadGrantRequest request)
    {
        if (!PurposeSpecs.TryGetValue(request.Purpose.Trim(), out var spec))
        {
            var supported = string.Join(", ", PurposeSpecs.Keys.OrderBy(k => k, StringComparer.Ordinal));
            return this.InvalidInput($"Unsupported upload purpose '{request.Purpose}'. Supported purposes: {supported}.");
        }

        if (spec.RequiredPolicy != null)
        {
            var auth = await authorizationService.AuthorizeAsync(User, spec.RequiredPolicy);
            if (!auth.Succeeded)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.Unauthorized,
                    Message = $"Your account lacks the '{spec.RequiredPolicy}' permission required for upload purpose '{spec.CanonicalName}'."
                });
            }
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var subfolder = spec.SubfolderFactory(userId);
        var uploadUrl = storage.GetUploadUrl(
            subfolder,
            isVault: spec.IsVault,
            maxSizeInMb: spec.MaxSizeInMb,
            allowedExtensions: spec.AllowedExtensions);

        var extensions = string.IsNullOrWhiteSpace(spec.AllowedExtensions)
            ? new List<string> { "*" }
            : spec.AllowedExtensions
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

        return this.Protocol(new FileUploadGrantResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully generated file upload grant.",
            Purpose = spec.CanonicalName,
            Subfolder = subfolder,
            IsVault = spec.IsVault,
            MaxSizeInMb = spec.MaxSizeInMb,
            AllowedExtensions = extensions,
            UploadUrl = uploadUrl
        });
    }
}
