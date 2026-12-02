using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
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

[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[Route("api/v1/users")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
public class UsersApiController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    RoleManager<IdentityRole> roleManager,
    StorageService storageService,
    ImageProcessingService imageProcessingService,
    GlobalSettingsService globalSettingsService) : ControllerBase
{
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? query,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        var clampedPage = Math.Max(1, page);
        var clampedSize = Math.Clamp(pageSize, 1, 100);

        var usersQuery = dbContext.Users.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            usersQuery = usersQuery.Where(u =>
                u.DisplayName.Contains(term) ||
                (u.UserName != null && u.UserName.Contains(term)) ||
                (u.Email != null && u.Email.Contains(term)));
        }

        var totalCount = await usersQuery.CountAsync();
        var users = await usersQuery
            .OrderBy(u => u.DisplayName)
            .Skip((clampedPage - 1) * clampedSize)
            .Take(clampedSize)
            .ToListAsync();

        return this.Protocol(new SearchUsersResponse
        {
            Code = Code.ResultShown,
            Message = "Users search completed.",
            TotalCount = totalCount,
            Users = users.Select(u => ToPublicSummary(u)).ToList()
        });
    }

    [HttpGet]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanReadUsers)]
    public async Task<IActionResult> List()
    {
        var canEditDetails = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanEditAndViewDetailsOfUsers);
        var users = await dbContext.Users
            .AsNoTracking()
            .OrderBy(u => u.CreationTime)
            .ToListAsync();

        var roleMap = await LoadUserRoleNamesAsync();

        return this.Protocol(new ListUsersResponse
        {
            Code = Code.ResultShown,
            Message = "Users retrieved.",
            Users = users.Select(u => ToSummary(u, roleMap.GetValueOrDefault(u.Id) ?? [], includeSensitive: canEditDetails)).ToList()
        });
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(string id)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.WrongKey, Message = "Authenticated user not found." });
        }

        var isSelf = string.Equals(currentUser.Id, id, StringComparison.Ordinal);
        var canReadUsers = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanReadUsers);
        var canEditDetails = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanEditAndViewDetailsOfUsers);
        var canViewLogs = canReadUsers || User.HasClaim(AppPermissions.Type, AppPermissionNames.CanViewUserOperationLog);

        if (!isSelf && !canReadUsers)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to view other users' details."
            });
        }

        var user = await dbContext.Users
            .AsNoTracking()
            .Include(u => u.Manager)
            .Include(u => u.SigningEntity)
            .FirstOrDefaultAsync(u => u.Id == id);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"User '{id}' was not found."
            });
        }

        var dto = await BuildUserDetailAsync(
            user,
            includeBank: canEditDetails || isSelf,
            includeSalary: canEditDetails,
            includeBankLogs: canViewLogs);

        return this.Protocol(new UserDetailResponse
        {
            Code = Code.ResultShown,
            Message = "User details retrieved.",
            User = dto
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanAddUsers)]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest request)
    {
        var validationError = await ValidateRelationsAsync(null, request.ManagerId, request.SigningEntityId);
        if (validationError != null)
        {
            return this.InvalidInput(validationError);
        }

        var user = new User
        {
            UserName = request.UserName.Trim(),
            DisplayName = request.DisplayName.Trim(),
            Email = request.Email.Trim(),
            CreationTime = request.CreationTime ?? DateTime.UtcNow,
            JobLevel = TrimOrNull(request.JobLevel),
            Title = TrimOrNull(request.Title),
            LegalName = TrimOrNull(request.LegalName),
            PhoneNumber = TrimOrNull(request.PhoneNumber),
            BaseSalary = request.BaseSalary,
            BankAccount = TrimOrNull(request.BankAccount),
            BankName = TrimOrNull(request.BankName),
            BankAccountName = TrimOrNull(request.BankAccountName),
            ManagerId = TrimOrNull(request.ManagerId),
            SigningEntityId = request.SigningEntityId,
            AvatarRelativePath = Entities.User.DefaultAvatarPath
        };

        var result = await userManager.CreateAsync(user, request.Password);
        if (!result.Succeeded)
        {
            return this.InvalidInput(string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        var reloaded = await dbContext.Users
            .AsNoTracking()
            .Include(u => u.Manager)
            .Include(u => u.SigningEntity)
            .SingleAsync(u => u.Id == user.Id);

        return this.Protocol(new UserDetailResponse
        {
            Code = Code.JobDone,
            Message = $"User '{reloaded.UserName}' created.",
            User = await BuildUserDetailAsync(reloaded, includeBank: true, includeSalary: true, includeBankLogs: true)
        });
    }

    [HttpPut("{id}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanEditAndViewDetailsOfUsers)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateUserRequest request)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.WrongKey, Message = "Authenticated user not found." });
        }

        var user = await userManager.FindByIdAsync(id);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"User '{id}' was not found." });
        }

        var relationError = await ValidateRelationsAsync(id, request.ManagerId, request.SigningEntityId);
        if (relationError != null)
        {
            return this.InvalidInput(relationError);
        }

        var newAvatar = TrimOrNull(request.AvatarRelativePath);
        if (newAvatar != null && !newAvatar.StartsWith("avatar", StringComparison.Ordinal))
        {
            return this.InvalidInput("AvatarRelativePath must start with 'avatar'.");
        }

        var newBankAccount = TrimOrNull(request.BankAccount);
        var newBankName = TrimOrNull(request.BankName);
        var newBankAccountName = TrimOrNull(request.BankAccountName);
        var bankChanged = user.BankAccount != newBankAccount ||
                          user.BankName != newBankName ||
                          user.BankAccountName != newBankAccountName;

        var newJobLevel = TrimOrNull(request.JobLevel);
        var newTitle = TrimOrNull(request.Title);
        var promotionChanged = user.JobLevel != newJobLevel || user.Title != newTitle;

        var oldBankAccount = user.BankAccount;
        var oldBankName = user.BankName;
        var oldBankAccountName = user.BankAccountName;
        var oldJobLevel = user.JobLevel;
        var oldTitle = user.Title;

        user.UserName = request.UserName.Trim();
        user.DisplayName = request.DisplayName.Trim();
        user.Email = request.Email.Trim();
        if (newAvatar != null)
        {
            user.AvatarRelativePath = newAvatar;
        }

        if (request.CreationTime.HasValue)
        {
            user.CreationTime = request.CreationTime.Value;
        }

        user.JobLevel = newJobLevel;
        user.Title = newTitle;
        user.LegalName = TrimOrNull(request.LegalName);
        user.PhoneNumber = TrimOrNull(request.PhoneNumber);
        user.BaseSalary = request.BaseSalary;
        user.BankAccount = newBankAccount;
        user.BankName = newBankName;
        user.BankAccountName = newBankAccountName;
        user.ManagerId = TrimOrNull(request.ManagerId);
        user.SigningEntityId = request.SigningEntityId;

        var updateResult = await userManager.UpdateAsync(user);
        if (!updateResult.Succeeded)
        {
            return this.InvalidInput(string.Join("; ", updateResult.Errors.Select(e => e.Description)));
        }

        if (!string.IsNullOrWhiteSpace(request.Password))
        {
            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            var passwordResult = await userManager.ResetPasswordAsync(user, token, request.Password);
            if (!passwordResult.Succeeded)
            {
                return this.InvalidInput(string.Join("; ", passwordResult.Errors.Select(e => e.Description)));
            }
        }

        if (bankChanged)
        {
            dbContext.BankCardChangeLogs.Add(new BankCardChangeLog
            {
                UserId = user.Id,
                OldBankCardNumber = oldBankAccount,
                NewBankCardNumber = newBankAccount,
                OldBankName = oldBankName,
                NewBankName = newBankName,
                OldBankAccountName = oldBankAccountName,
                NewBankAccountName = newBankAccountName,
                ChangedByUserId = currentUser.Id,
                ChangeTime = DateTime.UtcNow
            });
        }

        if (promotionChanged)
        {
            dbContext.PromotionHistories.Add(new PromotionHistory
            {
                UserId = user.Id,
                OldJobLevel = oldJobLevel,
                NewJobLevel = newJobLevel,
                OldTitle = oldTitle,
                NewTitle = newTitle,
                PromoterId = currentUser.Id,
                ChangeTime = DateTime.UtcNow
            });
        }

        if (bankChanged || promotionChanged)
        {
            await dbContext.SaveChangesAsync();
        }

        var reloaded = await dbContext.Users
            .AsNoTracking()
            .Include(u => u.Manager)
            .Include(u => u.SigningEntity)
            .SingleAsync(u => u.Id == user.Id);

        return this.Protocol(new UserDetailResponse
        {
            Code = Code.JobDone,
            Message = $"User '{reloaded.UserName}' updated.",
            User = await BuildUserDetailAsync(reloaded, includeBank: true, includeSalary: true, includeBankLogs: true)
        });
    }

    [HttpPut("{id}/roles")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanAssignRoleToUser)]
    public async Task<IActionResult> UpdateRoles(string id, [FromBody] UpdateUserRolesRequest request)
    {
        var user = await userManager.FindByIdAsync(id);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"User '{id}' was not found." });
        }

        var targetRoles = request.Roles
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var roleName in targetRoles)
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                return this.InvalidInput($"Role '{roleName}' does not exist.");
            }
        }

        var currentRoles = await userManager.GetRolesAsync(user);
        var toAdd = targetRoles.Except(currentRoles, StringComparer.Ordinal).ToList();
        var toRemove = currentRoles.Except(targetRoles, StringComparer.Ordinal).ToList();

        if (toAdd.Count > 0)
        {
            var addResult = await userManager.AddToRolesAsync(user, toAdd);
            if (!addResult.Succeeded)
            {
                return this.InvalidInput(string.Join("; ", addResult.Errors.Select(e => e.Description)));
            }
        }

        if (toRemove.Count > 0)
        {
            var removeResult = await userManager.RemoveFromRolesAsync(user, toRemove);
            if (!removeResult.Succeeded)
            {
                return this.InvalidInput(string.Join("; ", removeResult.Errors.Select(e => e.Description)));
            }
        }

        var reloaded = await dbContext.Users
            .AsNoTracking()
            .Include(u => u.Manager)
            .Include(u => u.SigningEntity)
            .SingleAsync(u => u.Id == user.Id);
        var canEditDetails = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanEditAndViewDetailsOfUsers);

        return this.Protocol(new UserDetailResponse
        {
            Code = Code.JobDone,
            Message = $"Roles updated for '{reloaded.UserName}'.",
            User = await BuildUserDetailAsync(reloaded, includeBank: canEditDetails, includeSalary: canEditDetails, includeBankLogs: true)
        });
    }

    [HttpDelete("{id}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanDeleteUsers)]
    public async Task<IActionResult> Delete(string id)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser != null && string.Equals(currentUser.Id, id, StringComparison.Ordinal))
        {
            return this.InvalidInput("You cannot delete your own account.");
        }

        var user = await userManager.FindByIdAsync(id);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"User '{id}' was not found." });
        }

        try
        {
            var result = await userManager.DeleteAsync(user);
            if (!result.Succeeded)
            {
                return this.InvalidInput(string.Join("; ", result.Errors.Select(e => e.Description)));
            }
        }
        catch (DbUpdateException)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Cannot delete user '{user.UserName}' because related records still reference this account."
            });
        }

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"User '{user.UserName}' deleted."
        });
    }

    [HttpPut("me/profile")]
    public async Task<IActionResult> UpdateMyProfile([FromBody] UpdateMyProfileRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.WrongKey, Message = "Authenticated user not found." });
        }

        if (request.DisplayName != null && request.DisplayName.Trim() != user.DisplayName)
        {
            var allowNickname = await globalSettingsService.GetBoolSettingAsync(SettingsMap.AllowUserAdjustNickname);
            if (!allowNickname)
            {
                return this.InvalidInput("Changing display name is currently disabled by administrator settings.");
            }

            user.DisplayName = request.DisplayName.Trim();
        }

        if (request.AvatarRelativePath != null)
        {
            var avatarPath = request.AvatarRelativePath.Trim();
            if (!avatarPath.StartsWith("avatar", StringComparison.Ordinal))
            {
                return this.InvalidInput("AvatarRelativePath must start with 'avatar'. Upload first using purpose 'avatar'.");
            }

            try
            {
                var physicalPath = storageService.GetFilePhysicalPath(avatarPath, isVault: false);
                if (!System.IO.File.Exists(physicalPath) || !await imageProcessingService.IsValidImageAsync(physicalPath))
                {
                    return this.InvalidInput("The specified avatar file does not exist or is not a valid image.");
                }
            }
            catch (ArgumentException)
            {
                return this.InvalidInput("Invalid avatar path.");
            }

            user.AvatarRelativePath = avatarPath;
        }

        if (request.LegalName != null)
        {
            user.LegalName = TrimOrNull(request.LegalName);
        }

        if (request.PhoneNumber != null)
        {
            user.PhoneNumber = TrimOrNull(request.PhoneNumber);
        }

        var oldBankAccount = user.BankAccount;
        var oldBankName = user.BankName;
        var oldBankAccountName = user.BankAccountName;

        if (request.BankAccount != null)
        {
            user.BankAccount = TrimOrNull(request.BankAccount);
        }

        if (request.BankName != null)
        {
            user.BankName = TrimOrNull(request.BankName);
        }

        if (request.BankAccountName != null)
        {
            user.BankAccountName = TrimOrNull(request.BankAccountName);
        }

        var bankChanged = oldBankAccount != user.BankAccount ||
                          oldBankName != user.BankName ||
                          oldBankAccountName != user.BankAccountName;

        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            return this.InvalidInput(string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        if (bankChanged)
        {
            dbContext.BankCardChangeLogs.Add(new BankCardChangeLog
            {
                UserId = user.Id,
                OldBankCardNumber = oldBankAccount,
                NewBankCardNumber = user.BankAccount,
                OldBankName = oldBankName,
                NewBankName = user.BankName,
                OldBankAccountName = oldBankAccountName,
                NewBankAccountName = user.BankAccountName,
                ChangedByUserId = user.Id,
                ChangeTime = DateTime.UtcNow
            });
            await dbContext.SaveChangesAsync();
        }

        var reloaded = await dbContext.Users
            .AsNoTracking()
            .Include(u => u.Manager)
            .Include(u => u.SigningEntity)
            .SingleAsync(u => u.Id == user.Id);
        var canEditDetails = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanEditAndViewDetailsOfUsers);
        var canViewLogs = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanReadUsers) ||
                          User.HasClaim(AppPermissions.Type, AppPermissionNames.CanViewUserOperationLog);

        return this.Protocol(new UserDetailResponse
        {
            Code = Code.JobDone,
            Message = "Profile updated.",
            User = await BuildUserDetailAsync(reloaded, includeBank: true, includeSalary: canEditDetails, includeBankLogs: canViewLogs)
        });
    }

    [HttpGet("report-line")]
    public async Task<IActionResult> ReportLine([FromQuery] string? userId)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.WrongKey, Message = "Authenticated user not found." });
        }

        var canViewReportLine = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanViewReportLine);
        var targetId = string.IsNullOrWhiteSpace(userId) ? currentUser.Id : userId.Trim();
        var isViewingSelf = string.Equals(targetId, currentUser.Id, StringComparison.Ordinal);

        if (!isViewingSelf && !canViewReportLine)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to view other employees' reporting lines."
            });
        }

        var targetUser = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetId);
        if (targetUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"User '{targetId}' was not found." });
        }

        var managerChain = new List<UserSummaryDto>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { targetUser.Id };
        string? warning = null;
        var nextManagerId = targetUser.ManagerId;
        while (!string.IsNullOrWhiteSpace(nextManagerId))
        {
            if (!visited.Add(nextManagerId))
            {
                warning = "Circular dependency detected in report line!";
                break;
            }

            var manager = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == nextManagerId);
            if (manager == null)
            {
                break;
            }

            managerChain.Add(ToPublicSummary(manager));
            nextManagerId = manager.ManagerId;
        }

        var subordinates = new List<UserSummaryDto>();
        var peers = new List<UserSummaryDto>();
        if (!isViewingSelf || canViewReportLine)
        {
            subordinates = (await dbContext.Users
                    .AsNoTracking()
                    .Where(u => u.ManagerId == targetUser.Id)
                    .OrderBy(u => u.DisplayName)
                    .ToListAsync())
                .Select(ToPublicSummary)
                .ToList();

            if (!string.IsNullOrWhiteSpace(targetUser.ManagerId))
            {
                peers = (await dbContext.Users
                        .AsNoTracking()
                        .Where(u => u.ManagerId == targetUser.ManagerId && u.Id != targetUser.Id)
                        .OrderBy(u => u.DisplayName)
                        .ToListAsync())
                    .Select(ToPublicSummary)
                    .ToList();
            }
        }

        return this.Protocol(new ReportLineResponse
        {
            Code = Code.ResultShown,
            Message = "Reporting line retrieved.",
            TargetUser = ToPublicSummary(targetUser),
            ManagerChain = managerChain,
            Subordinates = subordinates,
            Peers = peers,
            Warning = warning
        });
    }

    [HttpGet("promotions")]
    public async Task<IActionResult> ListPromotions([FromQuery] int take = 100)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.WrongKey, Message = "Authenticated user not found." });
        }

        var clampedTake = Math.Clamp(take, 1, 500);
        var yearStart = new DateTime(DateTime.UtcNow.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var totalThisYear = await dbContext.PromotionHistories
            .AsNoTracking()
            .CountAsync(p => p.ChangeTime >= yearStart);
        var myCount = await dbContext.PromotionHistories
            .AsNoTracking()
            .CountAsync(p => p.UserId == currentUser.Id);

        var histories = await dbContext.PromotionHistories
            .AsNoTracking()
            .Include(p => p.User)
            .Include(p => p.Promoter)
            .OrderByDescending(p => p.ChangeTime)
            .Take(clampedTake)
            .ToListAsync();

        return this.Protocol(new ListPromotionsResponse
        {
            Code = Code.ResultShown,
            Message = "Promotion histories retrieved.",
            TotalPromotionsThisYear = totalThisYear,
            MyPromotionCount = myCount,
            HasNeverBeenPromoted = myCount == 0,
            Histories = histories.Select(ToPromotionDto).ToList()
        });
    }

    [HttpPost("promotions")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanEditAndViewDetailsOfUsers)]
    public async Task<IActionResult> CreatePromotion([FromBody] CreatePromotionRequest request)
    {
        var currentUser = await userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.WrongKey, Message = "Authenticated user not found." });
        }

        var targetUser = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == request.UserId.Trim());
        if (targetUser == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"User '{request.UserId}' was not found."
            });
        }

        var history = new PromotionHistory
        {
            UserId = targetUser.Id,
            OldJobLevel = targetUser.JobLevel,
            NewJobLevel = request.NewJobLevel.Trim(),
            OldTitle = targetUser.Title,
            NewTitle = request.NewTitle.Trim(),
            PromoterId = currentUser.Id,
            ChangeTime = DateTime.UtcNow
        };

        targetUser.JobLevel = history.NewJobLevel;
        targetUser.Title = history.NewTitle;

        dbContext.PromotionHistories.Add(history);
        await dbContext.SaveChangesAsync();

        history.User = targetUser;
        history.Promoter = currentUser;

        return this.Protocol(new PromotionResponse
        {
            Code = Code.JobDone,
            Message = $"Promotion recorded for '{targetUser.DisplayName}'.",
            Promotion = ToPromotionDto(history)
        });
    }

    private async Task<string?> ValidateRelationsAsync(string? userId, string? managerId, int? signingEntityId)
    {
        var trimmedManagerId = TrimOrNull(managerId);
        if (trimmedManagerId != null)
        {
            if (userId != null && string.Equals(userId, trimmedManagerId, StringComparison.Ordinal))
            {
                return "A user cannot be their own manager.";
            }

            var manager = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == trimmedManagerId);
            if (manager == null)
            {
                return $"Manager user '{trimmedManagerId}' was not found.";
            }

            if (userId != null)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal) { userId, trimmedManagerId };
                var nextId = manager.ManagerId;
                while (!string.IsNullOrWhiteSpace(nextId))
                {
                    if (string.Equals(nextId, userId, StringComparison.Ordinal))
                    {
                        return "Assigning this manager would create a circular reporting line.";
                    }

                    if (!visited.Add(nextId))
                    {
                        break;
                    }

                    var lookupId = nextId;
                    nextId = await dbContext.Users
                        .AsNoTracking()
                        .Where(u => u.Id == lookupId)
                        .Select(u => u.ManagerId)
                        .FirstOrDefaultAsync();
                }
            }
        }

        if (signingEntityId.HasValue &&
            !await dbContext.CompanyEntities.AsNoTracking().AnyAsync(e => e.Id == signingEntityId.Value))
        {
            return $"Signing company entity #{signingEntityId.Value} was not found.";
        }

        return null;
    }

    private async Task<Dictionary<string, List<string>>> LoadUserRoleNamesAsync()
    {
        var pairs = await (
            from ur in dbContext.UserRoles.AsNoTracking()
            join r in dbContext.Roles.AsNoTracking() on ur.RoleId equals r.Id
            select new { ur.UserId, RoleName = r.Name ?? string.Empty }
        ).ToListAsync();

        return pairs
            .GroupBy(p => p.UserId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.RoleName).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);
    }

    private async Task<UserDetailDto> BuildUserDetailAsync(
        User user,
        bool includeBank,
        bool includeSalary,
        bool includeBankLogs)
    {
        var roles = (await userManager.GetRolesAsync(user))
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();

        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var roleName in roles)
        {
            var role = await roleManager.FindByNameAsync(roleName);
            if (role == null) continue;
            var claims = await roleManager.GetClaimsAsync(role);
            foreach (var claim in claims.Where(c => c.Type == AppPermissions.Type))
            {
                permissions.Add(claim.Value);
            }
        }

        var logs = new List<BankCardChangeLogDto>();
        if (includeBankLogs)
        {
            var rawLogs = await dbContext.BankCardChangeLogs
                .AsNoTracking()
                .Include(l => l.ChangedByUser)
                .Where(l => l.UserId == user.Id)
                .OrderByDescending(l => l.ChangeTime)
                .Take(50)
                .ToListAsync();
            logs = rawLogs.Select(l => new BankCardChangeLogDto
            {
                Id = l.Id,
                UserId = l.UserId,
                OldBankCardNumber = l.OldBankCardNumber,
                NewBankCardNumber = l.NewBankCardNumber,
                OldBankName = l.OldBankName,
                NewBankName = l.NewBankName,
                OldBankAccountName = l.OldBankAccountName,
                NewBankAccountName = l.NewBankAccountName,
                ChangeTime = l.ChangeTime,
                ChangedByUserId = l.ChangedByUserId,
                ChangedByDisplayName = l.ChangedByUser?.DisplayName
            }).ToList();
        }

        return new UserDetailDto
        {
            Id = user.Id,
            UserName = user.UserName ?? string.Empty,
            DisplayName = user.DisplayName,
            Email = user.Email,
            LegalName = user.LegalName,
            PhoneNumber = user.PhoneNumber,
            JobLevel = user.JobLevel,
            Title = user.Title,
            AvatarRelativePath = user.AvatarRelativePath,
            AvatarUrl = storageService.RelativePathToInternetUrl(user.AvatarRelativePath, isVault: false),
            CreationTime = user.CreationTime,
            ManagerId = user.ManagerId,
            ManagerDisplayName = user.Manager?.DisplayName,
            SigningEntityId = user.SigningEntityId,
            SigningEntityName = user.SigningEntity?.CompanyName,
            BaseSalary = includeSalary ? user.BaseSalary : null,
            BankName = includeBank ? user.BankName : null,
            BankAccount = includeBank ? user.BankAccount : null,
            BankAccountName = includeBank ? user.BankAccountName : null,
            Roles = roles,
            Permissions = permissions.OrderBy(p => p, StringComparer.Ordinal).ToList(),
            BankCardChangeLogs = logs
        };
    }

    private UserSummaryDto ToPublicSummary(User u) => new()
    {
        Id = u.Id,
        UserName = u.UserName ?? string.Empty,
        DisplayName = u.DisplayName,
        JobLevel = u.JobLevel,
        Title = u.Title,
        AvatarRelativePath = u.AvatarRelativePath,
        AvatarUrl = storageService.RelativePathToInternetUrl(u.AvatarRelativePath, isVault: false)
    };

    private UserSummaryDto ToSummary(User u, List<string> roles, bool includeSensitive) => new()
    {
        Id = u.Id,
        UserName = u.UserName ?? string.Empty,
        DisplayName = u.DisplayName,
        Email = u.Email,
        JobLevel = u.JobLevel,
        Title = u.Title,
        AvatarRelativePath = u.AvatarRelativePath,
        AvatarUrl = storageService.RelativePathToInternetUrl(u.AvatarRelativePath, isVault: false),
        ManagerId = u.ManagerId,
        SigningEntityId = u.SigningEntityId,
        CreationTime = u.CreationTime,
        Roles = roles,
        BaseSalary = includeSensitive ? u.BaseSalary : null,
        BankName = includeSensitive ? u.BankName : null,
        BankAccount = includeSensitive ? u.BankAccount : null,
        BankAccountName = includeSensitive ? u.BankAccountName : null
    };

    private static PromotionHistoryDto ToPromotionDto(PromotionHistory p) => new()
    {
        Id = p.Id,
        UserId = p.UserId,
        UserName = p.User?.UserName,
        UserDisplayName = p.User?.DisplayName,
        OldJobLevel = p.OldJobLevel,
        NewJobLevel = p.NewJobLevel,
        OldTitle = p.OldTitle,
        NewTitle = p.NewTitle,
        ChangeTime = p.ChangeTime,
        PromoterId = p.PromoterId,
        PromoterDisplayName = p.Promoter?.DisplayName
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
