using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/passwords")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class PasswordsApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager,
    RoleManager<IdentityRole> roleManager,
    IAuthorizationService authorizationService,
    StorageService storageService,
    PasswordSecretService passwordSecretService,
    ILogger<PasswordsApiController> logger) : ControllerBase
{
    private const string AttachmentFolder = "password-attachments";

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool all = false)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var canManageAny = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAnyPassword)).Succeeded;
        if (all && !canManageAny)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = $"Listing all vault passwords requires '{AppPermissionNames.CanManageAnyPassword}'."
            });
        }

        var myPasswords = await context.Passwords
            .AsNoTracking()
            .Include(p => p.Creator)
            .Where(p => p.CreatorId == user.Id)
            .OrderByDescending(p => p.CreationTime)
            .ToListAsync();

        var userRoleNames = await userManager.GetRolesAsync(user);
        var userRoleIds = await roleManager.Roles
            .AsNoTracking()
            .Where(r => r.Name != null && userRoleNames.Contains(r.Name))
            .Select(r => r.Id)
            .ToListAsync();

        var shares = await context.PasswordShares
            .AsNoTracking()
            .Include(s => s.Password)
                .ThenInclude(p => p.Creator)
            .Where(s => s.SharedWithUserId == user.Id ||
                        (s.SharedWithRoleId != null && userRoleIds.Contains(s.SharedWithRoleId)))
            .OrderByDescending(s => s.CreationTime)
            .ToListAsync();

        var sharedSummaries = shares
            .Where(s => !string.Equals(s.Password.CreatorId, user.Id, StringComparison.Ordinal))
            .GroupBy(s => s.PasswordId)
            .Select(g =>
            {
                var best = g.OrderByDescending(x => x.Permission).ThenByDescending(x => x.CreationTime).First();
                return MapSummary(best.Password, best.Permission);
            })
            .OrderByDescending(p => p.CreationTime)
            .ToList();

        List<PasswordSummaryDto> allPasswords = [];
        if (all)
        {
            var allEntities = await context.Passwords
                .AsNoTracking()
                .Include(p => p.Creator)
                .OrderByDescending(p => p.CreationTime)
                .ToListAsync();
            allPasswords = allEntities.Select(p => MapSummary(p, SharePermission.Editable)).ToList();
        }

        return this.Protocol(new PasswordListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved passwords.",
            MyPasswords = myPasswords.Select(p => MapSummary(p, SharePermission.Editable)).ToList(),
            SharedWithMe = sharedSummaries,
            AllPasswords = allPasswords
        });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var password = await context.Passwords
            .AsNoTracking()
            .Include(p => p.Creator)
            .FirstOrDefaultAsync(p => p.Id == id);
        if (password == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Password not found." });
        }

        var (permission, canManageShares) = await GetUserPermissionAsync(password, user);
        if (permission == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "You do not have permission to view this password." });
        }

        return this.Protocol(new PasswordDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved password.",
            Password = MapDetail(password, permission.Value, canManageShares)
        });
    }

    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CanAddGlobalPassword)]
    public async Task<IActionResult> Create([FromBody] CreatePasswordRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var title = request.Title.Trim();
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrEmpty(request.Secret))
        {
            return this.InvalidInput("Title and Secret are required.");
        }

        var filePath = TrimOrNull(request.FilePath);
        if (filePath != null && !IsExistingVaultAttachment(filePath))
        {
            return this.InvalidInput("FilePath must reference an uploaded vault file under 'password-attachments/'.");
        }

        var password = new Password
        {
            Title = title,
            Account = TrimOrNull(request.Account),
            Secret = passwordSecretService.ProtectPlaintext(request.Secret),
            Note = passwordSecretService.ProtectNote(request.Note),
            FilePath = filePath,
            ExpirationDate = request.ExpirationDate,
            CreatorId = user.Id,
            CreationTime = DateTime.UtcNow
        };
        context.Passwords.Add(password);
        await context.SaveChangesAsync();

        password.Creator = user;
        return this.Protocol(new PasswordDetailResponse
        {
            Code = Code.JobDone,
            Message = "Password created.",
            Password = MapDetail(password, SharePermission.Editable, canManageShares: true)
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdatePasswordRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var password = await context.Passwords
            .Include(p => p.Creator)
            .FirstOrDefaultAsync(p => p.Id == id);
        if (password == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Password not found." });
        }

        var (permission, canManageShares) = await GetUserPermissionAsync(password, user);
        if (permission != SharePermission.Editable)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "You do not have edit permission for this password." });
        }

        var title = request.Title.Trim();
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrEmpty(request.Secret))
        {
            return this.InvalidInput("Title and Secret are required.");
        }

        var newFilePath = TrimOrNull(request.FilePath);
        var oldFilePath = password.FilePath;
        if (newFilePath != null &&
            !string.Equals(newFilePath, oldFilePath, StringComparison.Ordinal) &&
            !IsExistingVaultAttachment(newFilePath))
        {
            return this.InvalidInput("FilePath must keep the existing value, be cleared, or reference an uploaded vault file under 'password-attachments/'.");
        }

        password.Title = title;
        password.Account = TrimOrNull(request.Account);
        password.Secret = passwordSecretService.ProtectPlaintext(request.Secret);
        password.Note = passwordSecretService.ProtectNote(request.Note);
        password.FilePath = newFilePath;
        password.ExpirationDate = request.ExpirationDate;

        await context.SaveChangesAsync();

        if (!string.IsNullOrWhiteSpace(oldFilePath) && !string.Equals(oldFilePath, newFilePath, StringComparison.Ordinal))
        {
            await DeleteAttachmentIfUnreferencedAsync(oldFilePath, password.Id);
        }

        return this.Protocol(new PasswordDetailResponse
        {
            Code = Code.JobDone,
            Message = "Password updated.",
            Password = MapDetail(password, SharePermission.Editable, canManageShares)
        });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var password = await context.Passwords.FirstOrDefaultAsync(p => p.Id == id);
        if (password == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Password not found." });
        }

        var canManageShares = await CanManageSharesAsync(password, user.Id);
        if (!canManageShares)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "Only the owner or an administrator with CanManageAnyPassword can delete this password."
            });
        }

        var oldFilePath = password.FilePath;
        context.Passwords.Remove(password);
        await context.SaveChangesAsync();

        if (!string.IsNullOrWhiteSpace(oldFilePath))
        {
            await DeleteAttachmentIfUnreferencedAsync(oldFilePath, id);
        }

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "Password deleted."
        });
    }

    [HttpGet("{id:guid}/shares")]
    public async Task<IActionResult> ListShares(Guid id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var password = await context.Passwords
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id);
        if (password == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Password not found." });
        }

        if (!await CanManageSharesAsync(password, user.Id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "Only the owner or an administrator with CanManageAnyPassword can manage password shares."
            });
        }

        var shares = await context.PasswordShares
            .AsNoTracking()
            .Include(s => s.SharedWithUser)
            .Where(s => s.PasswordId == id)
            .OrderByDescending(s => s.CreationTime)
            .ToListAsync();

        var roleIds = shares.Select(s => s.SharedWithRoleId).Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.Ordinal).ToList();
        var roleNames = roleIds.Count == 0
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : await roleManager.Roles
                .AsNoTracking()
                .Where(r => roleIds.Contains(r.Id))
                .ToDictionaryAsync(r => r.Id, r => r.Name ?? r.Id, StringComparer.Ordinal);

        return this.Protocol(new PasswordShareListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved password shares.",
            PasswordId = password.Id,
            PasswordTitle = password.Title,
            Shares = shares.Select(s => MapShare(s, roleNames)).ToList()
        });
    }

    [HttpPost("{id:guid}/shares")]
    public async Task<IActionResult> AddShare(Guid id, [FromBody] AddPasswordShareRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var password = await context.Passwords.FirstOrDefaultAsync(p => p.Id == id);
        if (password == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Password not found." });
        }

        if (!await CanManageSharesAsync(password, user.Id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "Only the owner or an administrator with CanManageAnyPassword can manage password shares."
            });
        }

        var targetUserId = TrimOrNull(request.TargetUserId);
        var targetRoleId = TrimOrNull(request.TargetRoleId);
        if ((targetUserId == null && targetRoleId == null) || (targetUserId != null && targetRoleId != null))
        {
            return this.InvalidInput("Specify exactly one of TargetUserId or TargetRoleId.");
        }

        if (!Enum.TryParse<SharePermission>(request.Permission.Trim(), ignoreCase: true, out var permission))
        {
            return this.InvalidInput($"Invalid share permission '{request.Permission}'. Allowed: {string.Join(", ", Enum.GetNames<SharePermission>())}.");
        }

        User? targetUser = null;
        string? roleName = null;
        if (targetUserId != null)
        {
            targetUser = await context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetUserId);
            if (targetUser == null)
            {
                return this.InvalidInput($"Target user '{targetUserId}' does not exist.");
            }

            if (await context.PasswordShares.AnyAsync(s => s.PasswordId == id && s.SharedWithUserId == targetUserId))
            {
                return this.Protocol(new AiurResponse { Code = Code.Conflict, Message = "This password is already shared with that user." });
            }
        }
        else
        {
            var targetRole = await roleManager.FindByIdAsync(targetRoleId!);
            if (targetRole == null)
            {
                return this.InvalidInput($"Target role '{targetRoleId}' does not exist.");
            }

            roleName = targetRole.Name;
            if (await context.PasswordShares.AnyAsync(s => s.PasswordId == id && s.SharedWithRoleId == targetRoleId))
            {
                return this.Protocol(new AiurResponse { Code = Code.Conflict, Message = "This password is already shared with that role." });
            }
        }

        var share = new PasswordShare
        {
            PasswordId = id,
            SharedWithUserId = targetUserId,
            SharedWithRoleId = targetRoleId,
            Permission = permission,
            CreationTime = DateTime.UtcNow
        };
        context.PasswordShares.Add(share);
        await context.SaveChangesAsync();

        var roleNames = roleName != null && targetRoleId != null
            ? new Dictionary<string, string>(StringComparer.Ordinal) { [targetRoleId] = roleName }
            : new Dictionary<string, string>(StringComparer.Ordinal);
        share.SharedWithUser = targetUser;

        return this.Protocol(new PasswordShareDetailResponse
        {
            Code = Code.JobDone,
            Message = "Password share added.",
            Share = MapShare(share, roleNames)
        });
    }

    [HttpDelete("{id:guid}/shares/{shareId:guid}")]
    public async Task<IActionResult> RemoveShare(Guid id, Guid shareId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var password = await context.Passwords
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id);
        if (password == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Password not found." });
        }

        if (!await CanManageSharesAsync(password, user.Id))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "Only the owner or an administrator with CanManageAnyPassword can manage password shares."
            });
        }

        var share = await context.PasswordShares.FirstOrDefaultAsync(s => s.Id == shareId && s.PasswordId == id);
        if (share == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "Password share not found." });
        }

        context.PasswordShares.Remove(share);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "Password share removed."
        });
    }

    private async Task<bool> CanManageSharesAsync(Password password, string userId)
    {
        if (string.Equals(password.CreatorId, userId, StringComparison.Ordinal))
        {
            return true;
        }

        return (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAnyPassword)).Succeeded;
    }

    private async Task<(SharePermission? Permission, bool CanManageShares)> GetUserPermissionAsync(Password password, User user)
    {
        if (await CanManageSharesAsync(password, user.Id))
        {
            return (SharePermission.Editable, true);
        }

        var userRoleNames = await userManager.GetRolesAsync(user);
        var userRoleIds = await roleManager.Roles
            .AsNoTracking()
            .Where(r => r.Name != null && userRoleNames.Contains(r.Name))
            .Select(r => r.Id)
            .ToListAsync();

        var bestShare = await context.PasswordShares
            .AsNoTracking()
            .Where(s => s.PasswordId == password.Id &&
                        (s.SharedWithUserId == user.Id ||
                         (s.SharedWithRoleId != null && userRoleIds.Contains(s.SharedWithRoleId))))
            .OrderByDescending(s => s.Permission)
            .FirstOrDefaultAsync();

        return (bestShare?.Permission, false);
    }

    private bool IsExistingVaultAttachment(string filePath)
    {
        if (!filePath.StartsWith(AttachmentFolder + "/", StringComparison.Ordinal))
        {
            return false;
        }

        var suffix = filePath[(AttachmentFolder.Length + 1)..];
        if (suffix.Length == 0 || suffix.Contains("..", StringComparison.Ordinal) || suffix.Contains('\\'))
        {
            return false;
        }

        try
        {
            var physicalPath = storageService.GetFilePhysicalPath(filePath, isVault: true);
            return System.IO.File.Exists(physicalPath);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private async Task DeleteAttachmentIfUnreferencedAsync(string filePath, Guid excludingPasswordId)
    {
        var stillReferenced = await context.Passwords.AnyAsync(p => p.Id != excludingPasswordId && p.FilePath == filePath);
        if (stillReferenced)
        {
            return;
        }

        try
        {
            var physicalPath = storageService.GetFilePhysicalPath(filePath, isVault: true);
            if (System.IO.File.Exists(physicalPath))
            {
                System.IO.File.Delete(physicalPath);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to clean up orphaned password attachment '{FilePath}'.", filePath);
        }
    }

    private static PasswordSummaryDto MapSummary(Password password, SharePermission permission) => new()
    {
        Id = password.Id,
        Title = password.Title,
        Account = password.Account,
        HasAttachment = !string.IsNullOrWhiteSpace(password.FilePath),
        CreatorId = password.CreatorId,
        CreatorDisplayName = password.Creator?.DisplayName,
        Permission = permission.ToString(),
        ExpirationDate = password.ExpirationDate,
        CreationTime = password.CreationTime
    };

    private PasswordDetailDto MapDetail(Password password, SharePermission permission, bool canManageShares) => new()
    {
        Id = password.Id,
        Title = password.Title,
        Account = password.Account,
        Secret = passwordSecretService.UnprotectStoredValue(password.Secret),
        Note = passwordSecretService.UnprotectStoredNote(password.Note),
        FilePath = password.FilePath,
        DownloadUrl = string.IsNullOrWhiteSpace(password.FilePath)
            ? null
            : storageService.RelativePathToInternetUrl(password.FilePath, isVault: true),
        CreatorId = password.CreatorId,
        CreatorDisplayName = password.Creator?.DisplayName,
        Permission = permission.ToString(),
        CanManageShares = canManageShares,
        ExpirationDate = password.ExpirationDate,
        CreationTime = password.CreationTime
    };

    private static PasswordShareDto MapShare(PasswordShare share, Dictionary<string, string> roleNames) => new()
    {
        Id = share.Id,
        PasswordId = share.PasswordId,
        SharedWithUserId = share.SharedWithUserId,
        SharedWithUserDisplayName = share.SharedWithUserId != null ? share.SharedWithUser.DisplayName : null,
        SharedWithRoleId = share.SharedWithRoleId,
        SharedWithRoleName = share.SharedWithRoleId != null
            ? roleNames.GetValueOrDefault(share.SharedWithRoleId, share.SharedWithRoleId)
            : null,
        Permission = share.Permission.ToString(),
        CreationTime = share.CreationTime
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
