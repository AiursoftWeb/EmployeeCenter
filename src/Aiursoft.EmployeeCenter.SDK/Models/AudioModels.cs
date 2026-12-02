using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class AudioSummaryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string MediaStatus { get; set; } = string.Empty;
    public string? MediaProcessingError { get; set; }
    public int AsrAttemptCount { get; set; }
    public int EmptyResultCount { get; set; }
    public string? AsrTerminalError { get; set; }
    public bool HasTranscript { get; set; }
    public bool IsEmptyResult { get; set; }
    public bool HasMeetingMinutes { get; set; }
    public bool MeetingMinutesOutdated { get; set; }
    public int MeetingMinutesAttemptCount { get; set; }
    public string? OwnerId { get; set; }
    public string? OwnerDisplayName { get; set; }
    public string Permission { get; set; } = string.Empty;
    public bool CanManage { get; set; }
    public DateTime CreateTime { get; set; }
}

public sealed class AudioDetailDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string? PendingFilePath { get; set; }
    public string? PlaybackUrl { get; set; }
    public string MediaStatus { get; set; } = string.Empty;
    public string? MediaProcessingError { get; set; }
    public int AsrAttemptCount { get; set; }
    public int EmptyResultCount { get; set; }
    public DateTime? LastAsrAttemptTime { get; set; }
    public string? AsrTerminalError { get; set; }
    public string? PlainText { get; set; }
    public int TranscriptRevision { get; set; }
    public long? TranscriptCreateTimeTicks { get; set; }
    public string? MeetingMinutesMarkdown { get; set; }
    public int MeetingMinutesTranscriptRevision { get; set; }
    public bool MeetingMinutesOutdated { get; set; }
    public int MeetingMinutesAttemptCount { get; set; }
    public string? OwnerId { get; set; }
    public string? OwnerDisplayName { get; set; }
    public string Permission { get; set; } = string.Empty;
    public bool CanManage { get; set; }
    public DateTime CreateTime { get; set; }
}

public sealed class AudioShareDto
{
    public int Id { get; set; }
    public int AudioId { get; set; }
    public string? SharedWithUserId { get; set; }
    public string? SharedWithUserDisplayName { get; set; }
    public string? SharedWithRoleId { get; set; }
    public string? SharedWithRoleName { get; set; }
    public string Permission { get; set; } = string.Empty;
    public DateTime CreationTime { get; set; }
}

public sealed class AudioListResponse : AiurResponse
{
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalCount { get; set; }
    public List<AudioSummaryDto> Audios { get; set; } = [];
}

public sealed class AudioDetailResponse : AiurResponse
{
    public AudioDetailDto Audio { get; set; } = new();
}

public sealed class AudioActionResponse : AiurResponse
{
    public bool Queued { get; set; }
}

public sealed class AudioShareListResponse : AiurResponse
{
    public int AudioId { get; set; }
    public string AudioName { get; set; } = string.Empty;
    public List<AudioShareDto> Shares { get; set; } = [];
}

public sealed class AudioShareDetailResponse : AiurResponse
{
    public AudioShareDto Share { get; set; } = new();
}

public sealed class CreateAudioRequest
{
    [Required]
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    public string FilePath { get; set; } = string.Empty;
}

public sealed class UpdateAudioRequest
{
    [MaxLength(200)]
    public string? Name { get; set; }

    [MaxLength(200)]
    public string? FilePath { get; set; }
}

public sealed class UpdateAudioTranscriptRequest
{
    [Required]
    public string PlainText { get; set; } = string.Empty;

    public int? ExpectedRevision { get; set; }
}

public sealed class UpdateAudioMeetingMinutesRequest
{
    [Required]
    public string MeetingMinutesMarkdown { get; set; } = string.Empty;

    public int? ExpectedTranscriptRevision { get; set; }
}

public sealed class AddAudioShareRequest
{
    [MaxLength(64)]
    public string? TargetUserId { get; set; }

    [MaxLength(450)]
    public string? TargetRoleId { get; set; }

    public string Permission { get; set; } = "ReadOnly";
}
