using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Canon.TaskQueue;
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

[Route("api/v1/audios")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AudiosApiController(
    EmployeeCenterDbContext context,
    AsrService asrService,
    ServiceTaskQueue taskQueue,
    AudioMediaQueueService mediaQueueService,
    MeetingMinutesQueueService meetingMinutesQueueService,
    AudioFileCleanupService fileCleanupService,
    StorageService storageService,
    UserManager<User> userManager,
    RoleManager<IdentityRole> roleManager,
    IAuthorizationService authorizationService,
    ILogger<AudiosApiController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var isManager = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAudio)).Succeeded;
        var userId = userManager.GetUserId(User);
        var userRoleIds = isManager ? [] : await GetUserRoleIdsAsync();

        IQueryable<Audio> query = context.Audios.AsNoTracking();
        if (!isManager)
        {
            query = query.Where(a =>
                a.OwnerId == userId ||
                a.AudioShares.Any(s =>
                    s.SharedWithUserId == userId ||
                    (s.SharedWithRoleId != null && userRoleIds.Contains(s.SharedWithRoleId))));
        }

        var totalCount = await query.CountAsync();
        var audios = await query
            .Include(a => a.Owner)
            .Include(a => a.AsrResult)
            .OrderByDescending(a => a.CreateTime)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var audioIds = audios.Select(a => a.Id).ToList();
        var matchingShares = isManager || audioIds.Count == 0
            ? []
            : await context.AudioShares
                .AsNoTracking()
                .Where(s => audioIds.Contains(s.AudioId))
                .Where(s => s.SharedWithUserId == userId ||
                            (s.SharedWithRoleId != null && userRoleIds.Contains(s.SharedWithRoleId)))
                .ToListAsync();

        var items = audios.Select(a =>
        {
            var canManage = isManager || (userId != null && string.Equals(a.OwnerId, userId, StringComparison.Ordinal));
            var permission = canManage
                ? SharePermission.Editable
                : matchingShares
                    .Where(s => s.AudioId == a.Id)
                    .Select(s => s.Permission)
                    .DefaultIfEmpty(SharePermission.ReadOnly)
                    .Max();
            var asr = a.AsrResult;
            return new AudioSummaryDto
            {
                Id = a.Id,
                Name = a.Name,
                MediaStatus = a.MediaStatus.ToString(),
                MediaProcessingError = a.MediaProcessingError,
                AsrAttemptCount = a.AsrAttemptCount,
                EmptyResultCount = a.EmptyResultCount,
                AsrTerminalError = a.AsrTerminalError,
                HasTranscript = asr != null && !string.IsNullOrEmpty(asr.PlainText),
                IsEmptyResult = asr != null && string.IsNullOrEmpty(asr.PlainText),
                HasMeetingMinutes = asr != null && !string.IsNullOrEmpty(asr.MeetingMinutesMarkdown),
                MeetingMinutesOutdated = asr != null && asr.TranscriptRevision != asr.MeetingMinutesTranscriptRevision,
                MeetingMinutesAttemptCount = asr?.MeetingMinutesAttemptCount ?? 0,
                OwnerId = a.OwnerId,
                OwnerDisplayName = a.Owner?.DisplayName,
                Permission = permission.ToString(),
                CanManage = canManage,
                CreateTime = a.CreateTime
            };
        }).ToList();

        return this.Protocol(new AudioListResponse
        {
            Code = Code.ResultShown,
            Message = "Audios retrieved.",
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount,
            Audios = items
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var audio = await context.Audios
            .AsNoTracking()
            .Include(a => a.Owner)
            .Include(a => a.AsrResult)
            .FirstOrDefaultAsync(a => a.Id == id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        return this.Protocol(new AudioDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Audio retrieved.",
            Audio = MapDetail(audio, access.Value.Permission, access.Value.CanManage)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageAudio)]
    public async Task<IActionResult> Create([FromBody] CreateAudioRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Not authenticated." });
        }

        if (!TryGetExistingAudioPath(request.FilePath, out var filePath))
        {
            return this.InvalidInput("Audio file is missing or invalid. Upload first using purpose 'audio'.");
        }

        var audio = new Audio
        {
            Name = request.Name.Trim(),
            FilePath = filePath,
            MediaStatus = AudioMediaStatus.Uploaded,
            CreateTime = DateTime.UtcNow,
            OwnerId = user.Id
        };

        context.Audios.Add(audio);
        await context.SaveChangesAsync();
        mediaQueueService.QueueIfNotActive(audio.Id);

        var loaded = await LoadAudioAsync(audio.Id);
        return this.Protocol(new AudioDetailResponse
        {
            Code = Code.JobDone,
            Message = "Audio created and queued for media processing.",
            Audio = MapDetail(loaded!, SharePermission.Editable, canManage: true)
        });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateAudioRequest request)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || access.Value.Permission != SharePermission.Editable)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Editable permission required to update this audio." });
        }

        var hasName = !string.IsNullOrWhiteSpace(request.Name);
        var hasFilePath = !string.IsNullOrWhiteSpace(request.FilePath);
        if (!hasName && !hasFilePath)
        {
            return this.InvalidInput("Provide at least name or filePath to update.");
        }

        if (hasName)
        {
            var newName = request.Name!.Trim();
            if (!string.Equals(audio.Name, newName, StringComparison.Ordinal))
            {
                audio.Name = newName;
                var asrResult = await context.AudioAsrResults.FindAsync(audio.Id);
                if (asrResult != null && !string.IsNullOrWhiteSpace(asrResult.PlainText))
                {
                    asrResult.TranscriptRevision++;
                    asrResult.MeetingMinutesAttemptCount = 0;
                    asrResult.LastMeetingMinutesAttemptTime = null;
                }
            }
        }

        var queuedMedia = false;
        if (hasFilePath)
        {
            if (!TryGetExistingAudioPath(request.FilePath!, out var newPath))
            {
                return this.InvalidInput("Audio file is missing or invalid. Upload first using purpose 'audio'.");
            }

            if (!string.Equals(audio.FilePath, newPath, StringComparison.Ordinal))
            {
                if (audio.MediaStatus == AudioMediaStatus.Processing)
                {
                    return this.Protocol(new AiurResponse
                    {
                        Code = Code.Conflict,
                        Message = "Another recording replacement is already being processed."
                    });
                }

                var abandonedPendingPath = audio.PendingFilePath;
                audio.PendingFilePath = newPath;
                audio.MediaStatus = AudioMediaStatus.Uploaded;
                audio.MediaProcessingError = null;
                audio.MediaProcessingToken = Guid.NewGuid().ToString("N");
                fileCleanupService.QueueDeletion(abandonedPendingPath);
                queuedMedia = true;
            }
        }

        await context.SaveChangesAsync();
        if (queuedMedia)
        {
            await fileCleanupService.TryCleanupQueuedAsync();
            mediaQueueService.QueueIfNotActive(audio.Id);
        }

        var loaded = await LoadAudioAsync(audio.Id);
        return this.Protocol(new AudioDetailResponse
        {
            Code = Code.JobDone,
            Message = "Audio updated.",
            Audio = MapDetail(loaded!, access.Value.Permission, access.Value.CanManage)
        });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || !access.Value.CanManage)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Only the owner or an audio manager can delete this audio." });
        }

        try
        {
            await asrService.CancelActiveTaskAsync(audio);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Deleting audio {AudioId} after its active ASR task could not be cancelled.", audio.Id);
        }

        var filePath = audio.FilePath;
        var pendingFilePath = audio.PendingFilePath;
        context.Audios.Remove(audio);
        fileCleanupService.QueueDeletion(filePath);
        fileCleanupService.QueueDeletion(pendingFilePath);
        await context.SaveChangesAsync();
        await fileCleanupService.TryCleanupQueuedAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Audio deleted." });
    }

    [HttpPut("{id:int}/transcript")]
    public async Task<IActionResult> UpdateTranscript(int id, [FromBody] UpdateAudioTranscriptRequest request)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || access.Value.Permission != SharePermission.Editable)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Editable permission required to edit transcript." });
        }

        var asrResult = await context.AudioAsrResults.FindAsync(id);
        if (asrResult == null || string.IsNullOrEmpty(asrResult.PlainText))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Transcript for audio #{id} not found." });
        }

        if (request.ExpectedRevision.HasValue && asrResult.TranscriptRevision != request.ExpectedRevision.Value)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Transcript revision mismatch (expected {request.ExpectedRevision.Value}, current {asrResult.TranscriptRevision})."
            });
        }

        if (!string.Equals(asrResult.PlainText, request.PlainText, StringComparison.Ordinal))
        {
            asrResult.PlainText = request.PlainText;
            asrResult.TranscriptRevision++;
            asrResult.MeetingMinutesAttemptCount = 0;
            asrResult.LastMeetingMinutesAttemptTime = null;
            await context.SaveChangesAsync();
        }

        var loaded = await LoadAudioAsync(id);
        return this.Protocol(new AudioDetailResponse
        {
            Code = Code.JobDone,
            Message = "Transcript updated.",
            Audio = MapDetail(loaded!, access.Value.Permission, access.Value.CanManage)
        });
    }

    [HttpPut("{id:int}/meeting-minutes")]
    public async Task<IActionResult> UpdateMeetingMinutes(int id, [FromBody] UpdateAudioMeetingMinutesRequest request)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || access.Value.Permission != SharePermission.Editable)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Editable permission required to edit meeting minutes." });
        }

        var asrResult = await context.AudioAsrResults.FindAsync(id);
        if (asrResult == null || string.IsNullOrWhiteSpace(asrResult.PlainText))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Transcript for audio #{id} not found." });
        }

        if (request.ExpectedTranscriptRevision.HasValue &&
            asrResult.TranscriptRevision != request.ExpectedTranscriptRevision.Value)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Conflict,
                Message = $"Transcript revision mismatch (expected {request.ExpectedTranscriptRevision.Value}, current {asrResult.TranscriptRevision})."
            });
        }

        asrResult.MeetingMinutesMarkdown = request.MeetingMinutesMarkdown.Trim();
        asrResult.MeetingMinutesTranscriptRevision = asrResult.TranscriptRevision;
        await context.SaveChangesAsync();

        var loaded = await LoadAudioAsync(id);
        return this.Protocol(new AudioDetailResponse
        {
            Code = Code.JobDone,
            Message = "Meeting minutes updated.",
            Audio = MapDetail(loaded!, access.Value.Permission, access.Value.CanManage)
        });
    }

    [HttpPost("{id:int}/regenerate-minutes")]
    public async Task<IActionResult> RegenerateMinutes(int id)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || access.Value.Permission != SharePermission.Editable)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Editable permission required to regenerate meeting minutes." });
        }

        var asrResult = await context.AudioAsrResults.FirstOrDefaultAsync(r => r.AudioId == id);
        if (asrResult == null || string.IsNullOrWhiteSpace(asrResult.PlainText))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Transcript for audio #{id} not found." });
        }

        var queued = meetingMinutesQueueService.QueueRetry(
            id,
            asrResult.TranscriptRevision,
            asrResult.CreateTime,
            asrResult.MeetingMinutesMarkdown);

        return this.Protocol(new AudioActionResponse
        {
            Code = Code.JobDone,
            Message = queued ? "Meeting minutes regeneration queued." : "Meeting minutes regeneration is already active or skipped.",
            Queued = queued
        });
    }

    [HttpPost("{id:int}/retry-media")]
    public async Task<IActionResult> RetryMedia(int id)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || !access.Value.CanManage)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Owner or audio manager permission required." });
        }

        if (audio.MediaStatus != AudioMediaStatus.Failed)
        {
            return this.InvalidInput($"Media retry is only valid when MediaStatus is Failed (current: {audio.MediaStatus}).");
        }

        if (!TryGetExistingAudioPath(audio.FilePath, out _))
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Source audio file is missing on disk."
            });
        }

        audio.MediaStatus = AudioMediaStatus.Uploaded;
        audio.MediaProcessingError = null;
        audio.MediaProcessingToken = Guid.NewGuid().ToString("N");
        await context.SaveChangesAsync();
        mediaQueueService.QueueIfNotActive(id);

        return this.Protocol(new AudioActionResponse
        {
            Code = Code.JobDone,
            Message = "Media processing retry queued.",
            Queued = true
        });
    }

    [HttpPost("{id:int}/reset-asr")]
    public async Task<IActionResult> ResetAsr(int id)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || !access.Value.CanManage)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Owner or audio manager permission required." });
        }

        if (audio.MediaStatus != AudioMediaStatus.Ready)
        {
            return this.InvalidInput($"ASR reset requires MediaStatus to be Ready (current: {audio.MediaStatus}).");
        }

        try
        {
            await asrService.CancelActiveTaskAsync(audio);
        }
        catch (Exception ex)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.UnknownError,
                Message = $"Failed to cancel active ASR task: {ex.Message}"
            });
        }

        var existingResult = await context.AudioAsrResults.FirstOrDefaultAsync(r => r.AudioId == id);
        if (existingResult != null)
        {
            context.AudioAsrResults.Remove(existingResult);
        }

        var segments = await context.AudioAsrSegments.Where(s => s.AudioId == id).ToListAsync();
        context.AudioAsrSegments.RemoveRange(segments);

        audio.AsrAttemptCount = 0;
        audio.EmptyResultCount = 0;
        audio.LastAsrAttemptTime = null;
        audio.AsrProcessingToken = Guid.NewGuid().ToString("N");
        audio.AsrActiveTaskId = null;
        audio.AsrTerminalError = null;
        await context.SaveChangesAsync();

        var token = audio.AsrProcessingToken;
        taskQueue.QueueWithDependency<AsrService>(
            queueName: "asr",
            taskName: $"Reset ASR for audio {id}",
            task: svc => svc.ProcessAudioAsrAsync(id, token));

        return this.Protocol(new AudioActionResponse
        {
            Code = Code.JobDone,
            Message = "ASR reset and re-queued.",
            Queued = true
        });
    }

    [HttpGet("{id:int}/shares")]
    public async Task<IActionResult> ListShares(int id)
    {
        var audio = await context.Audios
            .AsNoTracking()
            .Include(a => a.AudioShares)
                .ThenInclude(s => s.SharedWithUser)
            .Include(a => a.AudioShares)
                .ThenInclude(s => s.SharedWithRole)
            .FirstOrDefaultAsync(a => a.Id == id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || !access.Value.CanManage)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Owner or audio manager permission required." });
        }

        return this.Protocol(new AudioShareListResponse
        {
            Code = Code.ResultShown,
            Message = "Audio shares retrieved.",
            AudioId = audio.Id,
            AudioName = audio.Name,
            Shares = audio.AudioShares.OrderBy(s => s.Id).Select(MapShare).ToList()
        });
    }

    [HttpPost("{id:int}/shares")]
    public async Task<IActionResult> AddShare(int id, [FromBody] AddAudioShareRequest request)
    {
        var audio = await context.Audios.FindAsync(id);
        if (audio == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio #{id} not found." });
        }

        var access = await GetAccessAsync(audio);
        if (access == null || !access.Value.CanManage)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Owner or audio manager permission required." });
        }

        if (!Enum.TryParse<SharePermission>(request.Permission.Trim(), ignoreCase: true, out var permission))
        {
            return this.InvalidInput($"Invalid permission '{request.Permission}'. Valid values: {string.Join(", ", Enum.GetNames<SharePermission>())}.");
        }

        var targetUserId = string.IsNullOrWhiteSpace(request.TargetUserId) ? null : request.TargetUserId.Trim();
        var targetRoleId = string.IsNullOrWhiteSpace(request.TargetRoleId) ? null : request.TargetRoleId.Trim();
        if ((targetUserId == null) == (targetRoleId == null))
        {
            return this.InvalidInput("Specify exactly one of targetUserId or targetRoleId.");
        }

        if (targetUserId != null && await userManager.FindByIdAsync(targetUserId) == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"User '{targetUserId}' not found." });
        }

        if (targetRoleId != null && await roleManager.FindByIdAsync(targetRoleId) == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Role '{targetRoleId}' not found." });
        }

        var exists = await context.AudioShares.AnyAsync(s =>
            s.AudioId == id &&
            ((targetUserId != null && s.SharedWithUserId == targetUserId) ||
             (targetRoleId != null && s.SharedWithRoleId == targetRoleId)));
        if (exists)
        {
            return this.Protocol(new AiurResponse { Code = Code.Conflict, Message = "Share already exists for this target." });
        }

        var share = new AudioShare
        {
            AudioId = id,
            SharedWithUserId = targetUserId,
            SharedWithRoleId = targetRoleId,
            Permission = permission
        };

        context.AudioShares.Add(share);
        await context.SaveChangesAsync();

        var loaded = await context.AudioShares
            .AsNoTracking()
            .Include(s => s.SharedWithUser)
            .Include(s => s.SharedWithRole)
            .FirstAsync(s => s.Id == share.Id);

        return this.Protocol(new AudioShareDetailResponse
        {
            Code = Code.JobDone,
            Message = "Audio share added.",
            Share = MapShare(loaded)
        });
    }

    [HttpDelete("{id:int}/shares/{shareId:int}")]
    public async Task<IActionResult> RemoveShare(int id, int shareId)
    {
        var share = await context.AudioShares
            .Include(s => s.Audio)
            .FirstOrDefaultAsync(s => s.Id == shareId && s.AudioId == id);
        if (share == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Audio share #{shareId} not found." });
        }

        var access = await GetAccessAsync(share.Audio);
        if (access == null || !access.Value.CanManage)
        {
            return this.Protocol(new AiurResponse { Code = Code.Unauthorized, Message = "Owner or audio manager permission required." });
        }

        context.AudioShares.Remove(share);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Audio share removed." });
    }

    private async Task<(SharePermission Permission, bool CanManage)?> GetAccessAsync(Audio audio)
    {
        var isManager = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageAudio)).Succeeded;
        if (isManager)
        {
            return (SharePermission.Editable, true);
        }

        var userId = userManager.GetUserId(User);
        if (userId != null && string.Equals(audio.OwnerId, userId, StringComparison.Ordinal))
        {
            return (SharePermission.Editable, true);
        }

        var userRoleIds = await GetUserRoleIdsAsync();
        var matching = await context.AudioShares
            .AsNoTracking()
            .Where(s => s.AudioId == audio.Id)
            .Where(s => s.SharedWithUserId == userId ||
                        (s.SharedWithRoleId != null && userRoleIds.Contains(s.SharedWithRoleId)))
            .OrderByDescending(s => s.Permission)
            .Select(s => (SharePermission?)s.Permission)
            .FirstOrDefaultAsync();

        return matching.HasValue ? (matching.Value, false) : null;
    }

    private async Task<List<string>> GetUserRoleIdsAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return [];
        var roleNames = await userManager.GetRolesAsync(user);
        if (roleNames.Count == 0) return [];
        return await roleManager.Roles
            .AsNoTracking()
            .Where(r => r.Name != null && roleNames.Contains(r.Name))
            .Select(r => r.Id)
            .ToListAsync();
    }

    private bool TryGetExistingAudioPath(string logicalPath, out string filePath)
    {
        filePath = string.Empty;
        try
        {
            var trimmed = logicalPath.Trim();
            var physicalPath = storageService.GetVaultSubfolderFilePhysicalPath(trimmed, "audio");
            if (!System.IO.File.Exists(physicalPath)) return false;
            filePath = trimmed;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private Task<Audio?> LoadAudioAsync(int id) =>
        context.Audios
            .AsNoTracking()
            .Include(a => a.Owner)
            .Include(a => a.AsrResult)
            .FirstOrDefaultAsync(a => a.Id == id);

    private AudioDetailDto MapDetail(Audio audio, SharePermission permission, bool canManage)
    {
        var asr = audio.AsrResult;
        return new AudioDetailDto
        {
            Id = audio.Id,
            Name = audio.Name,
            FilePath = audio.FilePath,
            PendingFilePath = audio.PendingFilePath,
            PlaybackUrl = string.IsNullOrWhiteSpace(audio.FilePath)
                ? null
                : storageService.RelativePathToInternetUrl(audio.FilePath, HttpContext, isVault: true),
            MediaStatus = audio.MediaStatus.ToString(),
            MediaProcessingError = audio.MediaProcessingError,
            AsrAttemptCount = audio.AsrAttemptCount,
            EmptyResultCount = audio.EmptyResultCount,
            LastAsrAttemptTime = audio.LastAsrAttemptTime,
            AsrTerminalError = audio.AsrTerminalError,
            PlainText = asr?.PlainText,
            TranscriptRevision = asr?.TranscriptRevision ?? 0,
            TranscriptCreateTimeTicks = asr?.CreateTime.Ticks,
            MeetingMinutesMarkdown = asr?.MeetingMinutesMarkdown,
            MeetingMinutesTranscriptRevision = asr?.MeetingMinutesTranscriptRevision ?? 0,
            MeetingMinutesOutdated = asr != null && asr.TranscriptRevision != asr.MeetingMinutesTranscriptRevision,
            MeetingMinutesAttemptCount = asr?.MeetingMinutesAttemptCount ?? 0,
            OwnerId = audio.OwnerId,
            OwnerDisplayName = audio.Owner?.DisplayName,
            Permission = permission.ToString(),
            CanManage = canManage,
            CreateTime = audio.CreateTime
        };
    }

    private static AudioShareDto MapShare(AudioShare share) => new()
    {
        Id = share.Id,
        AudioId = share.AudioId,
        SharedWithUserId = share.SharedWithUserId,
        SharedWithUserDisplayName = share.SharedWithUser?.DisplayName,
        SharedWithRoleId = share.SharedWithRoleId,
        SharedWithRoleName = share.SharedWithRole?.Name,
        Permission = share.Permission.ToString(),
        CreationTime = share.CreationTime
    };
}
