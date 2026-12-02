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

[Route("api/v1/blueprints")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class BlueprintsApiController(
    EmployeeCenterDbContext context,
    UserManager<User> userManager) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? folderId = null)
    {
        BlueprintFolder? currentFolder = null;
        if (folderId.HasValue)
        {
            currentFolder = await context.BlueprintFolders
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == folderId.Value);
            if (currentFolder == null)
            {
                return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint folder #{folderId.Value} not found." });
            }
        }

        var subFolders = await context.BlueprintFolders
            .AsNoTracking()
            .Where(f => f.ParentFolderId == folderId)
            .OrderBy(f => f.Name)
            .ToListAsync();

        var blueprints = await context.Blueprints
            .AsNoTracking()
            .Include(b => b.Author)
            .Include(b => b.Folder)
            .Where(b => b.FolderId == folderId)
            .OrderByDescending(b => b.CreationTime)
            .ToListAsync();

        return this.Protocol(new BlueprintListResponse
        {
            Code = Code.ResultShown,
            Message = "Blueprints retrieved.",
            CurrentFolder = currentFolder == null ? null : MapFolder(currentFolder),
            SubFolders = subFolders.Select(MapFolder).ToList(),
            Blueprints = blueprints.Select(MapSummary).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var blueprint = await context.Blueprints
            .AsNoTracking()
            .Include(b => b.Author)
            .Include(b => b.Folder)
            .FirstOrDefaultAsync(b => b.Id == id);
        if (blueprint == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint #{id} not found." });
        }

        return this.Protocol(new BlueprintDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Blueprint retrieved.",
            Blueprint = MapDetail(blueprint)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageBlueprints)]
    public async Task<IActionResult> Create([FromBody] SaveBlueprintRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        if (request.FolderId.HasValue &&
            !await context.BlueprintFolders.AnyAsync(f => f.Id == request.FolderId.Value))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint folder #{request.FolderId.Value} not found." });
        }

        var blueprint = new Blueprint
        {
            Title = request.Title.Trim(),
            Content = request.Content,
            FolderId = request.FolderId,
            AuthorId = user.Id,
            CreationTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow
        };

        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();

        var loaded = await context.Blueprints
            .AsNoTracking()
            .Include(b => b.Author)
            .Include(b => b.Folder)
            .FirstAsync(b => b.Id == blueprint.Id);

        return this.Protocol(new BlueprintDetailResponse
        {
            Code = Code.JobDone,
            Message = "Blueprint created.",
            Blueprint = MapDetail(loaded)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageBlueprints)]
    public async Task<IActionResult> Update(int id, [FromBody] SaveBlueprintRequest request)
    {
        var blueprint = await context.Blueprints.FindAsync(id);
        if (blueprint == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint #{id} not found." });
        }

        if (request.FolderId.HasValue &&
            !await context.BlueprintFolders.AnyAsync(f => f.Id == request.FolderId.Value))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint folder #{request.FolderId.Value} not found." });
        }

        blueprint.Title = request.Title.Trim();
        blueprint.Content = request.Content;
        blueprint.FolderId = request.FolderId;
        blueprint.UpdateTime = DateTime.UtcNow;

        await context.SaveChangesAsync();

        var loaded = await context.Blueprints
            .AsNoTracking()
            .Include(b => b.Author)
            .Include(b => b.Folder)
            .FirstAsync(b => b.Id == blueprint.Id);

        return this.Protocol(new BlueprintDetailResponse
        {
            Code = Code.JobDone,
            Message = "Blueprint updated.",
            Blueprint = MapDetail(loaded)
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageBlueprints)]
    public async Task<IActionResult> Delete(int id)
    {
        var blueprint = await context.Blueprints.FindAsync(id);
        if (blueprint == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint #{id} not found." });
        }

        context.Blueprints.Remove(blueprint);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Blueprint deleted." });
    }

    [HttpGet("folders")]
    public async Task<IActionResult> ListFolders()
    {
        var folders = await context.BlueprintFolders
            .AsNoTracking()
            .OrderBy(f => f.ParentFolderId)
            .ThenBy(f => f.Name)
            .ToListAsync();

        return this.Protocol(new BlueprintFolderListResponse
        {
            Code = Code.ResultShown,
            Message = "Blueprint folders retrieved.",
            Folders = folders.Select(MapFolder).ToList()
        });
    }

    [HttpPost("folders")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageBlueprints)]
    public async Task<IActionResult> CreateFolder([FromBody] SaveBlueprintFolderRequest request)
    {
        var name = request.Name.Trim();
        if (request.ParentFolderId.HasValue &&
            !await context.BlueprintFolders.AnyAsync(f => f.Id == request.ParentFolderId.Value))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Parent blueprint folder #{request.ParentFolderId.Value} not found."
            });
        }

        if (await context.BlueprintFolders.AnyAsync(f => f.ParentFolderId == request.ParentFolderId && f.Name == name))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A blueprint folder named '{name}' already exists in the target location."
            });
        }

        var folder = new BlueprintFolder
        {
            Name = name,
            ParentFolderId = request.ParentFolderId,
            CreateTime = DateTime.UtcNow
        };

        context.BlueprintFolders.Add(folder);
        await context.SaveChangesAsync();

        return this.Protocol(new BlueprintFolderDetailResponse
        {
            Code = Code.JobDone,
            Message = "Blueprint folder created.",
            Folder = MapFolder(folder)
        });
    }

    [HttpPut("folders/{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageBlueprints)]
    public async Task<IActionResult> UpdateFolder(int id, [FromBody] SaveBlueprintFolderRequest request)
    {
        var folder = await context.BlueprintFolders.FindAsync(id);
        if (folder == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint folder #{id} not found." });
        }

        if (request.ParentFolderId.HasValue &&
            !await context.BlueprintFolders.AnyAsync(f => f.Id == request.ParentFolderId.Value))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Parent blueprint folder #{request.ParentFolderId.Value} not found."
            });
        }

        if (await IsFolderChildOfAsync(folder.Id, request.ParentFolderId))
        {
            return this.InvalidInput("Cannot move a folder into itself or one of its descendants.");
        }

        var name = request.Name.Trim();
        if (await context.BlueprintFolders.AnyAsync(f =>
                f.Id != folder.Id && f.ParentFolderId == request.ParentFolderId && f.Name == name))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A blueprint folder named '{name}' already exists in the target location."
            });
        }

        folder.Name = name;
        folder.ParentFolderId = request.ParentFolderId;
        await context.SaveChangesAsync();

        return this.Protocol(new BlueprintFolderDetailResponse
        {
            Code = Code.JobDone,
            Message = "Blueprint folder updated.",
            Folder = MapFolder(folder)
        });
    }

    [HttpDelete("folders/{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageBlueprints)]
    public async Task<IActionResult> DeleteFolder(int id)
    {
        var folder = await context.BlueprintFolders
            .Include(f => f.SubFolders)
            .Include(f => f.Blueprints)
            .FirstOrDefaultAsync(f => f.Id == id);
        if (folder == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Blueprint folder #{id} not found." });
        }

        if (folder.SubFolders.Count > 0 || folder.Blueprints.Count > 0)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Blueprint folder is not empty. Remove its subfolders and blueprints first."
            });
        }

        context.BlueprintFolders.Remove(folder);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Blueprint folder deleted." });
    }

    private async Task<bool> IsFolderChildOfAsync(int sourceFolderId, int? targetFolderId)
    {
        var current = targetFolderId;
        var visited = new HashSet<int>();
        while (current.HasValue)
        {
            var currentId = current.Value;
            if (currentId == sourceFolderId) return true;
            if (!visited.Add(currentId)) return true;
            var parent = await context.BlueprintFolders
                .AsNoTracking()
                .Where(f => f.Id == currentId)
                .Select(f => f.ParentFolderId)
                .FirstOrDefaultAsync();
            current = parent;
        }
        return false;
    }

    private static BlueprintFolderDto MapFolder(BlueprintFolder folder) => new()
    {
        Id = folder.Id,
        Name = folder.Name,
        ParentFolderId = folder.ParentFolderId,
        CreateTime = folder.CreateTime
    };

    private static BlueprintSummaryDto MapSummary(Blueprint b) => new()
    {
        Id = b.Id,
        Title = b.Title,
        FolderId = b.FolderId,
        FolderName = b.Folder?.Name,
        AuthorId = b.AuthorId,
        AuthorDisplayName = b.Author?.DisplayName,
        CreationTime = b.CreationTime,
        UpdateTime = b.UpdateTime
    };

    private static BlueprintDetailDto MapDetail(Blueprint b) => new()
    {
        Id = b.Id,
        Title = b.Title,
        Content = b.Content,
        FolderId = b.FolderId,
        FolderName = b.Folder?.Name,
        AuthorId = b.AuthorId,
        AuthorDisplayName = b.Author?.DisplayName,
        CreationTime = b.CreationTime,
        UpdateTime = b.UpdateTime
    };
}
