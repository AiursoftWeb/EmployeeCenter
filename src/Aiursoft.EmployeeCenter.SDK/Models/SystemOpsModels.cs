using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

// ---- AI Assistant ----

public sealed class AiChatMessageDto
{
    [Required]
    public string Role { get; set; } = "user"; // user or assistant

    [Required]
    public string Content { get; set; } = string.Empty;
}

public sealed class AskAiRequest
{
    [Required]
    public string Question { get; set; } = string.Empty;

    public List<AiChatMessageDto?>? History { get; set; } = [];

    [MaxLength(64)]
    public string? Language { get; set; }
}

public sealed class AskAiResponse : AiurResponse
{
    public string TaskId { get; set; } = string.Empty;
    public string Status { get; set; } = "Processing";
}

public sealed class AiTaskStatusResponse : AiurResponse
{
    public string TaskId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty; // Processing, Completed, Error
    public string? Answer { get; set; }
    public string? ErrorMessage { get; set; }
}

// ---- Global Settings ----

public sealed class GlobalSettingDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = string.Empty;
    public bool IsSecret { get; set; }
    public bool IsConfigured { get; set; }
    public bool IsOverriddenByConfig { get; set; }
    public Dictionary<string, string>? ChoiceOptions { get; set; }
}

public sealed class GlobalSettingListResponse : AiurResponse
{
    public List<GlobalSettingDto> Settings { get; set; } = [];
}

public sealed class GlobalSettingDetailResponse : AiurResponse
{
    public GlobalSettingDto Setting { get; set; } = new();
}

public sealed class UpdateGlobalSettingRequest
{
    [MaxLength(4000)]
    public string Value { get; set; } = string.Empty;
}

// ---- Background Jobs ----

public sealed class RegisteredJobDto
{
    public string JobTypeName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public double? PeriodSeconds { get; set; }
    public double? StartDelaySeconds { get; set; }
    public DateTime? LastRunAt { get; set; }
}

public sealed class BackgroundJobRunDto
{
    public Guid JobId { get; set; }
    public string JobName { get; set; } = string.Empty;
    public string QueueName { get; set; } = string.Empty;
    public string ServiceTypeName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime QueuedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class BackgroundJobsResponse : AiurResponse
{
    public List<RegisteredJobDto> RegisteredJobs { get; set; } = [];
    public List<BackgroundJobRunDto> RecentRuns { get; set; } = [];
}

public sealed class TriggerJobRequest
{
    [Required]
    [MaxLength(200)]
    public string JobTypeName { get; set; } = string.Empty;
}

// ---- System ----

public sealed class MigrationEntryDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTime? AppliedAtUtc { get; set; }
}

public sealed class SystemRuntimeInfoDto
{
    public string OsDescription { get; set; } = string.Empty;
    public bool Is64BitOperatingSystem { get; set; }
    public string MachineName { get; set; } = string.Empty;
    public string DotNetVersion { get; set; } = string.Empty;
    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public bool Is64BitProcess { get; set; }
    public DateTime ProcessStartTimeUtc { get; set; }
    public DateTime ServerTimeUtc { get; set; }
    public double UptimeSeconds { get; set; }
    public double WorkingSetMb { get; set; }
    public double GcTotalMemoryMb { get; set; }
    public bool IsInContainer { get; set; }
    public string OsArchitecture { get; set; } = string.Empty;
    public string ProcessArchitecture { get; set; } = string.Empty;
    public int ProcessorCount { get; set; }
    public string GcMode { get; set; } = string.Empty;
    public int ThreadCount { get; set; }
    public string EnvironmentName { get; set; } = string.Empty;
}

public sealed class SystemInfoResponse : AiurResponse
{
    public SystemRuntimeInfoDto Runtime { get; set; } = new();
    public Dictionary<string, long> TableCounts { get; set; } = new();
    public int TotalDefinedMigrations { get; set; }
    public List<MigrationEntryDto> AppliedMigrations { get; set; } = [];
    public List<string> PendingMigrations { get; set; } = [];
}
