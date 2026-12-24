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

[Route("api/v1/contracts")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ContractsApiController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    StorageService storageService,
    OcrService ocrService,
    ILogger<ContractsApiController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? folderId)
    {
        var canViewHistory = await CanViewContractHistoryAsync();

        ContractFolder? currentFolder = null;
        if (folderId.HasValue)
        {
            currentFolder = await dbContext.ContractFolders
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == folderId.Value);
            if (currentFolder == null)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"Contract folder #{folderId.Value} was not found."
                });
            }
        }

        var subFolders = await dbContext.ContractFolders
            .AsNoTracking()
            .Where(f => f.ParentFolderId == folderId)
            .OrderBy(f => f.Name)
            .Select(f => new ContractFolderDto
            {
                Id = f.Id,
                Name = f.Name,
                ParentFolderId = f.ParentFolderId,
                CreateTime = f.CreateTime,
                SubFolderCount = f.SubFolders.Count,
                ContractCount = canViewHistory ? f.Contracts.Count : f.Contracts.Count(c => c.IsPublic)
            })
            .ToListAsync();

        var contracts = await dbContext.Contracts
            .AsNoTracking()
            .Include(c => c.Folder)
            .Where(c => c.FolderId == folderId)
            .Where(c => canViewHistory || c.IsPublic)
            .OrderByDescending(c => c.CreateTime)
            .ToListAsync();

        return this.Protocol(new ListContractsResponse
        {
            Code = Code.ResultShown,
            Message = "Contracts retrieved.",
            CurrentFolderId = currentFolder?.Id,
            CurrentFolderName = currentFolder?.Name,
            SubFolders = subFolders,
            Contracts = contracts.Select(c => ToDto(c, ocrResult: null)).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var canViewHistory = await CanViewContractHistoryAsync();

        var contract = await dbContext.Contracts
            .AsNoTracking()
            .Include(c => c.Folder)
            .FirstOrDefaultAsync(c => c.Id == id && (c.IsPublic || canViewHistory));

        if (contract == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract #{id} was not found."
            });
        }

        var ocrResult = await dbContext.ContractOcrResults
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ContractId == id);

        return this.Protocol(new ContractResponse
        {
            Code = Code.ResultShown,
            Message = "Contract retrieved.",
            Contract = ToDto(contract, ocrResult)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Create([FromBody] SaveContractRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.InvalidInput("Contract name is required.");
        }

        if (!Enum.TryParse<ContractStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            var valid = string.Join(", ", Enum.GetNames<ContractStatus>());
            return this.InvalidInput($"Invalid contract status '{request.Status}'. Valid values: {valid}.");
        }

        if (status == ContractStatus.Invalid &&
            !(await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanVoidContract)).Succeeded)
        {
            return Forbid(ApiKeyAuthenticationHandler.SchemeName);
        }

        var fileError = ValidateContractFilePath(request.FilePath, out var normalizedFilePath);
        if (fileError != null)
        {
            return this.InvalidInput(fileError);
        }

        ContractFolder? folder = null;
        if (request.FolderId.HasValue)
        {
            folder = await dbContext.ContractFolders.FindAsync(request.FolderId.Value);
            if (folder == null)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"Contract folder #{request.FolderId.Value} was not found."
                });
            }
        }

        await SetContractActorAsync();

        var contract = new Contract
        {
            Name = request.Name.Trim(),
            FilePath = normalizedFilePath,
            Status = status,
            IsPublic = request.IsPublic,
            FolderId = request.FolderId,
            Folder = folder,
            CreateTime = DateTime.UtcNow
        };

        dbContext.Contracts.Add(contract);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new ContractResponse
        {
            Code = Code.JobDone,
            Message = $"Contract #{contract.Id} created.",
            Contract = ToDto(contract, ocrResult: null)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Update(int id, [FromBody] SaveContractRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.InvalidInput("Contract name is required.");
        }

        if (!Enum.TryParse<ContractStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            var valid = string.Join(", ", Enum.GetNames<ContractStatus>());
            return this.InvalidInput($"Invalid contract status '{request.Status}'. Valid values: {valid}.");
        }

        var contract = await dbContext.Contracts
            .Include(c => c.Folder)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (contract == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract #{id} was not found."
            });
        }

        if (status == ContractStatus.Invalid &&
            contract.Status != ContractStatus.Invalid &&
            !(await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanVoidContract)).Succeeded)
        {
            return Forbid(ApiKeyAuthenticationHandler.SchemeName);
        }

        var fileError = ValidateContractFilePath(request.FilePath, out var normalizedFilePath);
        if (fileError != null)
        {
            return this.InvalidInput(fileError);
        }

        ContractFolder? folder = null;
        if (request.FolderId.HasValue)
        {
            folder = await dbContext.ContractFolders.FindAsync(request.FolderId.Value);
            if (folder == null)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"Contract folder #{request.FolderId.Value} was not found."
                });
            }
        }

        var oldFilePath = contract.FilePath;
        contract.Name = request.Name.Trim();
        contract.Status = status;
        contract.IsPublic = request.IsPublic;
        contract.FolderId = request.FolderId;
        contract.Folder = folder;
        contract.FilePath = normalizedFilePath;

        if (!string.Equals(oldFilePath, normalizedFilePath, StringComparison.Ordinal))
        {
            var oldOcr = await dbContext.ContractOcrResults.FirstOrDefaultAsync(r => r.ContractId == contract.Id);
            if (oldOcr != null)
            {
                dbContext.ContractOcrResults.Remove(oldOcr);
            }

            contract.OcrAttemptCount = 0;
            contract.EmptyResultCount = 0;
            contract.LastOcrAttemptTime = null;
        }

        await SetContractActorAsync();
        await dbContext.SaveChangesAsync();

        if (!string.Equals(oldFilePath, normalizedFilePath, StringComparison.Ordinal))
        {
            await DeleteUnusedContractFileAsync(oldFilePath);
        }

        var ocrResult = await dbContext.ContractOcrResults
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ContractId == contract.Id);

        return this.Protocol(new ContractResponse
        {
            Code = Code.JobDone,
            Message = $"Contract #{contract.Id} updated.",
            Contract = ToDto(contract, ocrResult)
        });
    }

    [HttpPost("{id:int}/move")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> Move(int id, [FromBody] MoveContractRequest request)
    {
        var contract = await dbContext.Contracts
            .Include(c => c.Folder)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (contract == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract #{id} was not found."
            });
        }

        ContractFolder? targetFolder = null;
        if (request.FolderId.HasValue)
        {
            targetFolder = await dbContext.ContractFolders.FindAsync(request.FolderId.Value);
            if (targetFolder == null)
            {
                return this.Protocol(new AiurResponse
                {
                    Code = Code.NotFound,
                    Message = $"Target contract folder #{request.FolderId.Value} was not found."
                });
            }
        }

        contract.FolderId = request.FolderId;
        contract.Folder = targetFolder;

        await SetContractActorAsync();
        await dbContext.SaveChangesAsync();

        var ocrResult = await dbContext.ContractOcrResults
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ContractId == contract.Id);

        return this.Protocol(new ContractResponse
        {
            Code = Code.JobDone,
            Message = $"Contract #{contract.Id} moved.",
            Contract = ToDto(contract, ocrResult)
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanDeleteContract)]
    public async Task<IActionResult> Delete(int id)
    {
        var contract = await dbContext.Contracts.FindAsync(id);
        if (contract == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract #{id} was not found."
            });
        }

        var filePath = contract.FilePath;
        await SetContractActorAsync();
        dbContext.Contracts.Remove(contract);
        await dbContext.SaveChangesAsync();
        await DeleteUnusedContractFileAsync(filePath);

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Contract #{id} deleted."
        });
    }

    [HttpGet("{id:int}/ocr")]
    public async Task<IActionResult> GetOcr(int id)
    {
        var canViewHistory = await CanViewContractHistoryAsync();

        var contract = await dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id && (c.IsPublic || canViewHistory));
        if (contract == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract #{id} was not found."
            });
        }

        var ocrResult = await dbContext.ContractOcrResults
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ContractId == id);

        return this.Protocol(new ContractOcrResponse
        {
            Code = Code.ResultShown,
            Message = "Contract OCR state retrieved.",
            ContractId = contract.Id,
            OcrAttemptCount = contract.OcrAttemptCount,
            EmptyResultCount = contract.EmptyResultCount,
            LastOcrAttemptTime = contract.LastOcrAttemptTime,
            Result = ocrResult == null ? null : ToOcrDto(ocrResult)
        });
    }

    [HttpPost("{id:int}/reset-ocr")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> ResetOcr(int id)
    {
        var contract = await dbContext.Contracts.FindAsync(id);
        if (contract == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract #{id} was not found."
            });
        }

        var existingResult = await dbContext.ContractOcrResults
            .FirstOrDefaultAsync(r => r.ContractId == id);
        if (existingResult != null)
        {
            dbContext.ContractOcrResults.Remove(existingResult);
        }

        contract.OcrAttemptCount = 0;
        contract.EmptyResultCount = 0;
        contract.LastOcrAttemptTime = null;

        await SetContractActorAsync();
        await dbContext.SaveChangesAsync();

        await ocrService.ProcessContractOcrAsync(id);

        var refreshed = await dbContext.Contracts
            .AsNoTracking()
            .FirstAsync(c => c.Id == id);
        var refreshedOcr = await dbContext.ContractOcrResults
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ContractId == id);

        return this.Protocol(new ContractOcrResponse
        {
            Code = Code.JobDone,
            Message = $"OCR reset and reprocessed for contract #{id}.",
            ContractId = refreshed.Id,
            OcrAttemptCount = refreshed.OcrAttemptCount,
            EmptyResultCount = refreshed.EmptyResultCount,
            LastOcrAttemptTime = refreshed.LastOcrAttemptTime,
            Result = refreshedOcr == null ? null : ToOcrDto(refreshedOcr)
        });
    }

    [HttpGet("history")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanViewContractHistory)]
    public async Task<IActionResult> History(
        [FromQuery] string? contractKey,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25)
    {
        var clampedPage = Math.Clamp(page, 1, 1000000);
        var clampedSize = Math.Clamp(pageSize, 1, 100);

        var query = dbContext.ContractChangeLogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(contractKey))
        {
            var key = contractKey.Trim();
            query = query.Where(log => log.ContractKey == key);
        }

        var logs = await query
            .OrderByDescending(log => log.CreatedAt)
            .ThenByDescending(log => log.Id)
            .Skip((clampedPage - 1) * clampedSize)
            .Take(clampedSize)
            .Select(log => new ContractChangeLogDto
            {
                Id = log.Id,
                ContractKey = log.ContractKey,
                ContractName = log.ContractName,
                Action = log.Action,
                UserId = log.UserId,
                UserName = log.UserName,
                BeforeJson = log.BeforeJson,
                AfterJson = log.AfterJson,
                CreatedAt = log.CreatedAt
            })
            .ToListAsync();

        return this.Protocol(new ContractHistoryResponse
        {
            Code = Code.ResultShown,
            Message = "Contract change history retrieved.",
            Logs = logs
        });
    }

    [HttpGet("folders")]
    public async Task<IActionResult> ListFolders(
        [FromQuery] int? parentFolderId,
        [FromQuery] bool all = false)
    {
        var canViewHistory = await CanViewContractHistoryAsync();

        var query = dbContext.ContractFolders.AsNoTracking();
        if (!all)
        {
            query = query.Where(f => f.ParentFolderId == parentFolderId);
        }

        var folders = await query
            .OrderBy(f => f.ParentFolderId)
            .ThenBy(f => f.Name)
            .Select(f => new ContractFolderDto
            {
                Id = f.Id,
                Name = f.Name,
                ParentFolderId = f.ParentFolderId,
                CreateTime = f.CreateTime,
                SubFolderCount = f.SubFolders.Count,
                ContractCount = canViewHistory ? f.Contracts.Count : f.Contracts.Count(c => c.IsPublic)
            })
            .ToListAsync();

        return this.Protocol(new ListContractFoldersResponse
        {
            Code = Code.ResultShown,
            Message = "Contract folders retrieved.",
            Folders = folders
        });
    }

    [HttpPost("folders")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> CreateFolder([FromBody] SaveContractFolderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.InvalidInput("Folder name is required.");
        }

        var name = request.Name.Trim();
        if (request.ParentFolderId.HasValue &&
            !await dbContext.ContractFolders.AnyAsync(f => f.Id == request.ParentFolderId.Value))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Parent folder #{request.ParentFolderId.Value} was not found."
            });
        }

        var duplicate = await dbContext.ContractFolders.AnyAsync(f =>
            f.ParentFolderId == request.ParentFolderId && f.Name == name);
        if (duplicate)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A folder named '{name}' already exists in this location."
            });
        }

        var folder = new ContractFolder
        {
            Name = name,
            ParentFolderId = request.ParentFolderId,
            CreateTime = DateTime.UtcNow
        };

        dbContext.ContractFolders.Add(folder);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new ContractFolderResponse
        {
            Code = Code.JobDone,
            Message = $"Contract folder #{folder.Id} created.",
            Folder = new ContractFolderDto
            {
                Id = folder.Id,
                Name = folder.Name,
                ParentFolderId = folder.ParentFolderId,
                CreateTime = folder.CreateTime,
                SubFolderCount = 0,
                ContractCount = 0
            }
        });
    }

    [HttpPut("folders/{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> UpdateFolder(int id, [FromBody] SaveContractFolderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return this.InvalidInput("Folder name is required.");
        }

        var folder = await dbContext.ContractFolders
            .Include(f => f.SubFolders)
            .Include(f => f.Contracts)
            .FirstOrDefaultAsync(f => f.Id == id);
        if (folder == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract folder #{id} was not found."
            });
        }

        if (request.ParentFolderId.HasValue &&
            !await dbContext.ContractFolders.AnyAsync(f => f.Id == request.ParentFolderId.Value))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Parent folder #{request.ParentFolderId.Value} was not found."
            });
        }

        if (await IsFolderChildOfAsync(folder.Id, request.ParentFolderId))
        {
            return this.InvalidInput("Cannot move a folder into itself or one of its descendants.");
        }

        var name = request.Name.Trim();
        var duplicate = await dbContext.ContractFolders.AnyAsync(f =>
            f.Id != id && f.ParentFolderId == request.ParentFolderId && f.Name == name);
        if (duplicate)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"A folder named '{name}' already exists in this location."
            });
        }

        folder.Name = name;
        folder.ParentFolderId = request.ParentFolderId;
        await dbContext.SaveChangesAsync();

        var canViewHistory = await CanViewContractHistoryAsync();
        return this.Protocol(new ContractFolderResponse
        {
            Code = Code.JobDone,
            Message = $"Contract folder #{folder.Id} updated.",
            Folder = new ContractFolderDto
            {
                Id = folder.Id,
                Name = folder.Name,
                ParentFolderId = folder.ParentFolderId,
                CreateTime = folder.CreateTime,
                SubFolderCount = folder.SubFolders.Count,
                ContractCount = canViewHistory ? folder.Contracts.Count : folder.Contracts.Count(c => c.IsPublic)
            }
        });
    }

    [HttpDelete("folders/{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanCreateContract)]
    public async Task<IActionResult> DeleteFolder(int id)
    {
        var folder = await dbContext.ContractFolders
            .Include(f => f.SubFolders)
            .Include(f => f.Contracts)
            .FirstOrDefaultAsync(f => f.Id == id);
        if (folder == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Contract folder #{id} was not found."
            });
        }

        if (folder.SubFolders.Any() || folder.Contracts.Any())
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = "Folder is not empty. Remove or move all sub-folders and contracts first."
            });
        }

        dbContext.ContractFolders.Remove(folder);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Contract folder #{id} deleted."
        });
    }

    private async Task<bool> CanViewContractHistoryAsync() =>
        (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewContractHistory)).Succeeded;

    private async Task SetContractActorAsync()
    {
        var actor = await userManager.GetUserAsync(User);
        dbContext.ContractActorId = actor?.Id;
        dbContext.ContractActorName = actor?.DisplayName ?? actor?.UserName ?? User.Identity?.Name ?? "Unknown user";
    }

    private string? ValidateContractFilePath(string filePath, out string normalizedPath)
    {
        normalizedPath = filePath.Trim();
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return "FilePath is required.";
        }

        if (!normalizedPath.StartsWith("contract/", StringComparison.Ordinal))
        {
            return "FilePath must start with 'contract/'. Upload first using purpose 'contract'.";
        }

        try
        {
            var physicalPath = storageService.GetVaultSubfolderFilePhysicalPath(normalizedPath, "contract");
            if (!System.IO.File.Exists(physicalPath))
            {
                return "FilePath does not exist on the server. Please upload the contract file first.";
            }
        }
        catch (ArgumentException)
        {
            return "FilePath is not a valid contract storage path.";
        }

        return null;
    }

    private async Task<bool> IsFolderChildOfAsync(int sourceFolderId, int? targetFolderId)
    {
        var visited = new HashSet<int> { sourceFolderId };
        var currentId = targetFolderId;
        while (currentId.HasValue)
        {
            if (!visited.Add(currentId.Value))
            {
                return true;
            }

            var lookupId = currentId.Value;
            currentId = await dbContext.ContractFolders
                .AsNoTracking()
                .Where(f => f.Id == lookupId)
                .Select(f => f.ParentFolderId)
                .FirstOrDefaultAsync();
        }

        return false;
    }

    private async Task DeleteUnusedContractFileAsync(string filePath)
    {
        if (await dbContext.Contracts.AnyAsync(c => c.FilePath == filePath))
        {
            return;
        }

        try
        {
            var path = storageService.GetVaultSubfolderFilePhysicalPath(filePath, "contract");
            if (System.IO.File.Exists(path))
            {
                System.IO.File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogWarning(exception, "Could not remove unused contract file {FilePath}", filePath);
        }
    }

    private ContractDto ToDto(Contract contract, ContractOcrResult? ocrResult) => new()
    {
        Id = contract.Id,
        Name = contract.Name,
        FilePath = contract.FilePath,
        DownloadUrl = string.IsNullOrWhiteSpace(contract.FilePath)
            ? null
            : storageService.RelativePathToInternetUrl(contract.FilePath, isVault: true),
        HistoryKey = contract.HistoryKey,
        Status = contract.Status.ToString(),
        IsPublic = contract.IsPublic,
        FolderId = contract.FolderId,
        FolderName = contract.Folder?.Name,
        CreateTime = contract.CreateTime,
        OcrAttemptCount = contract.OcrAttemptCount,
        EmptyResultCount = contract.EmptyResultCount,
        LastOcrAttemptTime = contract.LastOcrAttemptTime,
        OcrResult = ocrResult == null ? null : ToOcrDto(ocrResult)
    };

    private static ContractOcrResultDto ToOcrDto(ContractOcrResult result) => new()
    {
        Id = result.Id,
        ContractId = result.ContractId,
        JsonResult = result.JsonResult,
        PlainText = result.PlainText,
        CreateTime = result.CreateTime
    };
}
