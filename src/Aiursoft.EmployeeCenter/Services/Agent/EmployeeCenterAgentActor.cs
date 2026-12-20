using System.Security.Claims;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Agent;

/// <summary>
/// Immutable, verified identity and authorization snapshot for one AI assistant request.
/// Always built from the authenticated HTTP <see cref="ClaimsPrincipal"/> and database role links,
/// never from client-supplied or model-supplied parameters.
/// </summary>
public sealed class EmployeeCenterAgentActor
{
    public string UserId { get; }
    public string DisplayName { get; }
    public string? Email { get; }
    public IReadOnlySet<string> Permissions { get; }
    public IReadOnlySet<string> RoleIds { get; }

    public EmployeeCenterAgentActor(
        string userId,
        string displayName,
        string? email,
        IEnumerable<string> permissions,
        IEnumerable<string> roleIds)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new ArgumentException("Authenticated user ID is required.", nameof(userId));
        }

        UserId = userId;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? userId : displayName;
        Email = string.IsNullOrWhiteSpace(email) ? null : email;
        Permissions = new HashSet<string>(permissions, StringComparer.Ordinal);
        RoleIds = new HashSet<string>(roleIds, StringComparer.Ordinal);
    }

    public bool HasPermission(string permission) => Permissions.Contains(permission);

    public bool HasAnyPermission(params string[] requiredPermissions) =>
        requiredPermissions.Any(Permissions.Contains);

    public void EnsurePermission(string permission)
    {
        if (!HasPermission(permission))
        {
            throw new UnauthorizedAccessException($"Permission '{permission}' is required.");
        }
    }

    public void EnsureAnyPermission(params string[] requiredPermissions)
    {
        if (!HasAnyPermission(requiredPermissions))
        {
            throw new UnauthorizedAccessException(
                $"One of the following permissions is required: {string.Join(", ", requiredPermissions)}.");
        }
    }

    public static async Task<EmployeeCenterAgentActor?> FromPrincipalAsync(
        ClaimsPrincipal? principal,
        EmployeeCenterDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        var permissions = principal
            .FindAll(AppPermissions.Type)
            .Select(claim => claim.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        var roleIds = await dbContext.UserRoles
            .AsNoTracking()
            .Where(ur => ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync(cancellationToken);

        var displayName = principal.FindFirstValue(UserClaimsPrincipalFactory.DisplayNameClaimType)
            ?? principal.Identity.Name
            ?? userId;
        var email = principal.FindFirstValue(ClaimTypes.Email);

        return new EmployeeCenterAgentActor(userId, displayName, email, permissions, roleIds);
    }
}
