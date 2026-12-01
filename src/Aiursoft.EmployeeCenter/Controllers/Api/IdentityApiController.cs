using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using EFCoreSecondLevelCacheInterceptor;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class IdentityApiController(
    EmployeeCenterDbContext db,
    UserManager<User> userManager,
    StorageService storage) : ControllerBase
{
    [HttpGet("whoami")]
    public async Task<IActionResult> WhoAmI()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.WrongKey,
                Message = "The authenticated user no longer exists."
            });
        }

        var roles = (await userManager.GetRolesAsync(user))
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var permissions = User.Claims
            .Where(c => c.Type == AppPermissions.Type)
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        ApiKeySummaryDto? keySummary = null;
        var authResult = await HttpContext.AuthenticateAsync(ApiKeyAuthenticationHandler.SchemeName);
        if (authResult.Properties?.Items.TryGetValue(ApiKeyAuthenticationHandler.PersonalKeyIdProperty, out var rawKeyId) == true &&
            int.TryParse(rawKeyId, out var keyId))
        {
            var key = await db.PersonalApiKeys
                .AsNoTracking()
                .NotCacheable()
                .SingleOrDefaultAsync(k => k.Id == keyId && k.UserId == user.Id, HttpContext.RequestAborted);
            if (key != null)
            {
                keySummary = new ApiKeySummaryDto
                {
                    Id = key.Id,
                    Name = key.Name,
                    Prefix = key.Prefix,
                    CreatedAt = key.CreatedAt,
                    ExpirationTime = key.ExpirationTime,
                    LastUsedAt = key.LastUsedAt,
                    TotalUses = key.TotalUses
                };
            }
        }

        return this.Protocol(new WhoAmIResponse
        {
            Code = Code.ResultShown,
            Message = "Authenticated user details retrieved.",
            UserId = user.Id,
            UserName = user.UserName ?? string.Empty,
            DisplayName = user.DisplayName,
            Email = user.Email ?? string.Empty,
            Title = user.Title,
            JobLevel = user.JobLevel,
            LegalName = user.LegalName,
            AvatarRelativePath = user.AvatarRelativePath,
            AvatarUrl = storage.RelativePathToInternetUrl(user.AvatarRelativePath, HttpContext),
            Roles = roles,
            Permissions = permissions,
            ApiKey = keySummary
        });
    }
}
