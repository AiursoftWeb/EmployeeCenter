using System.Security.Claims;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[Route("api/v1/roles")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
public class RolesApiController(
    EmployeeCenterDbContext dbContext,
    RoleManager<IdentityRole> roleManager,
    UserManager<User> userManager) : ControllerBase
{
    [HttpGet]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanReadRoles)]
    public async Task<IActionResult> List()
    {
        var roles = await roleManager.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync();
        var userCounts = await dbContext.UserRoles
            .AsNoTracking()
            .GroupBy(ur => ur.RoleId)
            .Select(g => new { RoleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RoleId, x => x.Count, StringComparer.Ordinal);
        var roleClaims = await dbContext.RoleClaims
            .AsNoTracking()
            .Where(rc => rc.ClaimType == AppPermissions.Type && rc.ClaimValue != null)
            .ToListAsync();
        var claimMap = roleClaims
            .GroupBy(rc => rc.RoleId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.ClaimValue!).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);

        return this.Protocol(new ListRolesResponse
        {
            Code = Code.ResultShown,
            Message = "Roles retrieved.",
            Roles = roles.Select(r => new RoleDto
            {
                Id = r.Id,
                Name = r.Name ?? string.Empty,
                UserCount = userCounts.GetValueOrDefault(r.Id),
                Permissions = claimMap.GetValueOrDefault(r.Id) ?? []
            }).ToList()
        });
    }

    [HttpGet("{id}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanReadRoles)]
    public async Task<IActionResult> Get(string id)
    {
        var role = await roleManager.FindByIdAsync(id);
        if (role == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Role '{id}' was not found." });
        }

        return this.Protocol(new RoleResponse
        {
            Code = Code.ResultShown,
            Message = "Role retrieved.",
            Role = await BuildRoleDetailAsync(role)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanAddRoles)]
    public async Task<IActionResult> Create([FromBody] SaveRoleRequest request)
    {
        var invalidPermission = FindUnknownPermission(request.Permissions);
        if (invalidPermission != null)
        {
            return this.InvalidInput($"Unknown permission key '{invalidPermission}'.");
        }

        var role = new IdentityRole(request.Name.Trim());
        var createResult = await roleManager.CreateAsync(role);
        if (!createResult.Succeeded)
        {
            return this.InvalidInput(string.Join("; ", createResult.Errors.Select(e => e.Description)));
        }

        foreach (var permission in request.Permissions.Distinct(StringComparer.Ordinal))
        {
            var claimResult = await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, permission));
            if (!claimResult.Succeeded)
            {
                return this.InvalidInput(string.Join("; ", claimResult.Errors.Select(e => e.Description)));
            }
        }

        return this.Protocol(new RoleResponse
        {
            Code = Code.JobDone,
            Message = $"Role '{role.Name}' created.",
            Role = await BuildRoleDetailAsync(role)
        });
    }

    [HttpPut("{id}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanEditRoles)]
    public async Task<IActionResult> Update(string id, [FromBody] SaveRoleRequest request)
    {
        var role = await roleManager.FindByIdAsync(id);
        if (role == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Role '{id}' was not found." });
        }

        var invalidPermission = FindUnknownPermission(request.Permissions);
        if (invalidPermission != null)
        {
            return this.InvalidInput($"Unknown permission key '{invalidPermission}'.");
        }

        role.Name = request.Name.Trim();
        var updateResult = await roleManager.UpdateAsync(role);
        if (!updateResult.Succeeded)
        {
            return this.InvalidInput(string.Join("; ", updateResult.Errors.Select(e => e.Description)));
        }

        var desiredPermissions = request.Permissions
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        var currentClaims = (await roleManager.GetClaimsAsync(role))
            .Where(c => c.Type == AppPermissions.Type)
            .ToList();
        var currentValues = currentClaims.Select(c => c.Value).ToHashSet(StringComparer.Ordinal);

        foreach (var claim in currentClaims.Where(c => !desiredPermissions.Contains(c.Value)))
        {
            await roleManager.RemoveClaimAsync(role, claim);
        }

        foreach (var perm in desiredPermissions.Where(p => !currentValues.Contains(p)))
        {
            await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, perm));
        }

        return this.Protocol(new RoleResponse
        {
            Code = Code.JobDone,
            Message = $"Role '{role.Name}' updated.",
            Role = await BuildRoleDetailAsync(role)
        });
    }

    [HttpDelete("{id}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanDeleteRoles)]
    public async Task<IActionResult> Delete(string id)
    {
        var role = await roleManager.FindByIdAsync(id);
        if (role == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Role '{id}' was not found." });
        }

        var result = await roleManager.DeleteAsync(role);
        if (!result.Succeeded)
        {
            return this.InvalidInput(string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Role '{role.Name}' deleted."
        });
    }

    [HttpGet("permissions")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanReadPermissions)]
    public async Task<IActionResult> ListPermissions()
    {
        var roleClaims = await dbContext.RoleClaims
            .AsNoTracking()
            .Where(rc => rc.ClaimType == AppPermissions.Type && rc.ClaimValue != null)
            .ToListAsync();
        var userRoles = await dbContext.UserRoles.AsNoTracking().ToListAsync();
        var usersByRole = userRoles
            .GroupBy(ur => ur.RoleId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.UserId).ToList(), StringComparer.Ordinal);

        var items = AppPermissions.GetAllPermissions().Select(desc =>
        {
            var matchedRoleIds = roleClaims
                .Where(rc => string.Equals(rc.ClaimValue, desc.Key, StringComparison.Ordinal))
                .Select(rc => rc.RoleId)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var userCount = matchedRoleIds
                .SelectMany(rid => usersByRole.GetValueOrDefault(rid) ?? [])
                .Distinct(StringComparer.Ordinal)
                .Count();

            return new PermissionDescriptorDto
            {
                Key = desc.Key,
                Name = desc.Name,
                Description = desc.Description,
                RoleCount = matchedRoleIds.Count,
                UserCount = userCount
            };
        }).ToList();

        return this.Protocol(new ListPermissionsResponse
        {
            Code = Code.ResultShown,
            Message = "Permissions retrieved.",
            Permissions = items
        });
    }

    private async Task<RoleDto> BuildRoleDetailAsync(IdentityRole role)
    {
        var claims = await roleManager.GetClaimsAsync(role);
        var permissions = claims
            .Where(c => c.Type == AppPermissions.Type)
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        var users = string.IsNullOrWhiteSpace(role.Name)
            ? []
            : (await userManager.GetUsersInRoleAsync(role.Name))
                .OrderBy(u => u.DisplayName, StringComparer.Ordinal)
                .Select(u => new UserSummaryDto
                {
                    Id = u.Id,
                    UserName = u.UserName ?? string.Empty,
                    DisplayName = u.DisplayName,
                    JobLevel = u.JobLevel,
                    Title = u.Title
                })
                .ToList();

        return new RoleDto
        {
            Id = role.Id,
            Name = role.Name ?? string.Empty,
            UserCount = users.Count,
            Permissions = permissions,
            Users = users
        };
    }

    private static string? FindUnknownPermission(IEnumerable<string> permissions)
    {
        var validKeys = AppPermissions.GetAllPermissions()
            .Select(p => p.Key)
            .ToHashSet(StringComparer.Ordinal);
        return permissions
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .FirstOrDefault(p => !validKeys.Contains(p));
    }
}
