using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Models;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/settings")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageGlobalSettings)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class GlobalSettingsApiController(GlobalSettingsService settingsService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List()
    {
        List<GlobalSettingDto> settings = [];
        foreach (var definition in SettingsMap.Definitions.Where(d => d.Key != SettingsMap.ServiceAuditScope))
        {
            settings.Add(await BuildDtoAsync(definition));
        }

        return this.Protocol(new GlobalSettingListResponse
        {
            Code = Code.ResultShown,
            Message = "Global settings retrieved.",
            Settings = settings
        });
    }

    [HttpGet("{key}")]
    public async Task<IActionResult> Get(string key)
    {
        var trimmed = key.Trim();
        if (string.Equals(trimmed, SettingsMap.ServiceAuditScope, StringComparison.OrdinalIgnoreCase))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "This internal setting cannot be accessed via the global settings API."
            });
        }

        var definition = SettingsMap.Definitions.FirstOrDefault(d =>
            string.Equals(d.Key, trimmed, StringComparison.OrdinalIgnoreCase));
        if (definition == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Setting '{trimmed}' not found." });
        }

        return this.Protocol(new GlobalSettingDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Global setting retrieved.",
            Setting = await BuildDtoAsync(definition)
        });
    }

    [HttpPut("{key}")]
    public async Task<IActionResult> Update(string key, [FromBody] UpdateGlobalSettingRequest request)
    {
        var trimmed = key.Trim();
        if (string.Equals(trimmed, SettingsMap.ServiceAuditScope, StringComparison.OrdinalIgnoreCase))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "This internal setting cannot be modified via the global settings API."
            });
        }

        var definition = SettingsMap.Definitions.FirstOrDefault(d =>
            string.Equals(d.Key, trimmed, StringComparison.OrdinalIgnoreCase));
        if (definition == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Setting '{trimmed}' not found." });
        }

        if (settingsService.IsOverriddenByConfig(definition.Key))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Setting '{definition.Key}' is overridden by application configuration and cannot be updated at runtime."
            });
        }

        try
        {
            await settingsService.UpdateSettingAsync(definition.Key, request.Value);
        }
        catch (InvalidOperationException ex)
        {
            return this.InvalidInput(ex.Message);
        }

        return this.Protocol(new GlobalSettingDetailResponse
        {
            Code = Code.JobDone,
            Message = $"Setting '{definition.Key}' updated.",
            Setting = await BuildDtoAsync(definition)
        });
    }

    private async Task<GlobalSettingDto> BuildDtoAsync(GlobalSettingDefinition definition)
    {
        var value = await settingsService.GetSettingValueAsync(definition.Key);
        var isSecret = definition.Type == SettingType.Secret;
        return new GlobalSettingDto
        {
            Key = definition.Key,
            Name = definition.Name,
            Description = definition.Description,
            Type = definition.Type.ToString(),
            Value = isSecret ? string.Empty : value,
            DefaultValue = isSecret ? string.Empty : definition.DefaultValue,
            IsSecret = isSecret,
            IsConfigured = !string.IsNullOrWhiteSpace(value),
            IsOverriddenByConfig = settingsService.IsOverriddenByConfig(definition.Key),
            ChoiceOptions = definition.ChoiceOptions
        };
    }
}
