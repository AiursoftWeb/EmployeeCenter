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

[Route("api/v1/ssh-keys")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class SshKeysApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager,
    IAuthorizationService authorizationService) : ControllerBase
{
    private const int MaxKeysPerUser = 5;

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? userId = null)
    {
        var currentUserId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(currentUserId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var targetUserId = string.IsNullOrWhiteSpace(userId) ? currentUserId : userId.Trim();
        if (!await CanManageUserAsync(currentUserId, targetUserId))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to view another user's SSH keys."
            });
        }

        var targetUser = await context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetUserId);
        if (targetUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"User '{targetUserId}' not found." });
        }

        var keys = await context.SshKeys
            .AsNoTracking()
            .Include(k => k.Owner)
            .Where(k => k.OwnerId == targetUserId)
            .OrderByDescending(k => k.CreationTime)
            .ToListAsync();

        return this.Protocol(new SshKeyListResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved SSH keys.",
            TargetUserId = targetUser.Id,
            TargetUserDisplayName = targetUser.DisplayName,
            Keys = keys.Select(MapKey).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var currentUserId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(currentUserId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var key = await context.SshKeys
            .AsNoTracking()
            .Include(k => k.Owner)
            .FirstOrDefaultAsync(k => k.Id == id);
        if (key == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "SSH key not found." });
        }

        if (!await CanManageUserAsync(currentUserId, key.OwnerId))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to view this SSH key."
            });
        }

        return this.Protocol(new SshKeyDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved SSH key.",
            Key = MapKey(key)
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSshKeyRequest request)
    {
        var currentUserId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(currentUserId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var targetUserId = string.IsNullOrWhiteSpace(request.TargetUserId) ? currentUserId : request.TargetUserId.Trim();
        if (!await CanManageUserAsync(currentUserId, targetUserId))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to add SSH keys for another user."
            });
        }

        var targetUser = await context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetUserId);
        if (targetUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"User '{targetUserId}' not found." });
        }

        var name = request.Name.Trim();
        var publicKey = request.PublicKey.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(publicKey))
        {
            return this.InvalidInput("Name and PublicKey are required.");
        }

        var existingCount = await context.SshKeys.CountAsync(k => k.OwnerId == targetUserId);
        if (existingCount >= MaxKeysPerUser)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A user can have at most {MaxKeysPerUser} SSH keys."
            });
        }

        var sshKey = new SshKey
        {
            OwnerId = targetUser.Id,
            Name = name,
            PublicKey = publicKey,
            CreationTime = DateTime.UtcNow
        };
        context.SshKeys.Add(sshKey);
        await context.SaveChangesAsync();

        sshKey.Owner = targetUser;
        return this.Protocol(new SshKeyDetailResponse
        {
            Code = Code.JobDone,
            Message = "SSH key created.",
            Key = MapKey(sshKey)
        });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateSshKeyRequest request)
    {
        var currentUserId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(currentUserId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var key = await context.SshKeys
            .Include(k => k.Owner)
            .FirstOrDefaultAsync(k => k.Id == id);
        if (key == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "SSH key not found." });
        }

        if (!await CanManageUserAsync(currentUserId, key.OwnerId))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to edit this SSH key."
            });
        }

        var name = request.Name.Trim();
        var publicKey = request.PublicKey.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(publicKey))
        {
            return this.InvalidInput("Name and PublicKey are required.");
        }

        key.Name = name;
        key.PublicKey = publicKey;
        await context.SaveChangesAsync();

        return this.Protocol(new SshKeyDetailResponse
        {
            Code = Code.JobDone,
            Message = "SSH key updated.",
            Key = MapKey(key)
        });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var currentUserId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(currentUserId))
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        var key = await context.SshKeys.FirstOrDefaultAsync(k => k.Id == id);
        if (key == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = "SSH key not found." });
        }

        if (!await CanManageUserAsync(currentUserId, key.OwnerId))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to delete this SSH key."
            });
        }

        context.SshKeys.Remove(key);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "SSH key deleted."
        });
    }

    private async Task<bool> CanManageUserAsync(string currentUserId, string targetUserId)
    {
        if (string.Equals(currentUserId, targetUserId, StringComparison.Ordinal))
        {
            return true;
        }

        return (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageSshKeys)).Succeeded;
    }

    private static SshKeyDto MapKey(SshKey key) => new()
    {
        Id = key.Id,
        OwnerId = key.OwnerId,
        OwnerDisplayName = key.Owner.DisplayName,
        Name = key.Name,
        PublicKey = key.PublicKey,
        CreationTime = key.CreationTime
    };
}
