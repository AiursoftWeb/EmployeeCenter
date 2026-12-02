using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

// ---- Onboarding ----

public sealed class OnboardingTaskDto
{
    public int Id { get; set; }
    public int Order { get; set; }
    public int ExpectedDurationSeconds { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string StartLink { get; set; } = string.Empty;
}

public sealed class MyOnboardingTaskDto
{
    public int Id { get; set; }
    public int Order { get; set; }
    public int ExpectedDurationSeconds { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string StartLink { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty; // NotStarted, InProgress, Completed
    public DateTime? StartTime { get; set; }
    public DateTime? CompletionTime { get; set; }
    public bool CanCompleteNow { get; set; }
}

public sealed class EmployeeOnboardingProgressDto
{
    public string UserId { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? Email { get; set; }
    public int CompletedTasksCount { get; set; }
    public int TotalTasksCount { get; set; }
    public double ProgressPercentage { get; set; }
}

public sealed class MyOnboardingResponse : AiurResponse
{
    public int CompletedCount { get; set; }
    public int TotalCount { get; set; }
    public List<MyOnboardingTaskDto> Tasks { get; set; } = [];
}

public sealed class OnboardingTaskActionResponse : AiurResponse
{
    public int TaskId { get; set; }
    public string StartLink { get; set; } = string.Empty;
    public DateTime StartTime { get; set; }
    public DateTime? CompletionTime { get; set; }
}

public sealed class OnboardingAdminListResponse : AiurResponse
{
    public List<OnboardingTaskDto> Tasks { get; set; } = [];
    public bool IncludesEmployeeProgress { get; set; }
    public List<EmployeeOnboardingProgressDto> EmployeeProgresses { get; set; } = [];
}

public sealed class OnboardingTaskDetailResponse : AiurResponse
{
    public OnboardingTaskDto Task { get; set; } = new();
}

public sealed class SaveOnboardingTaskRequest
{
    public int Order { get; set; }
    public int ExpectedDurationSeconds { get; set; } = 300;

    [Required]
    [MaxLength(100)]
    public string Title { get; set; } = string.Empty;

    [Required]
    public string Description { get; set; } = string.Empty;

    [Required]
    [MaxLength(500)]
    public string StartLink { get; set; } = string.Empty;
}

// ---- Certificates ----

public sealed class CertificateCultureDto
{
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}

public sealed class CertificateCulturesResponse : AiurResponse
{
    public List<CertificateCultureDto> Cultures { get; set; } = [];
}

public sealed class GenerateCertificateRequest
{
    [Required]
    [MaxLength(32)]
    public string Type { get; set; } = "Employment"; // Employment or Income

    [MaxLength(16)]
    public string Language { get; set; } = "zh-CN";

    [MaxLength(255)]
    public string? UserId { get; set; }
}

public sealed class CertificateResponse : AiurResponse
{
    public string Type { get; set; } = string.Empty;
    public string NormalizedLanguage { get; set; } = string.Empty;
    public string Direction { get; set; } = "ltr";
    public string TargetUserId { get; set; } = string.Empty;
    public string TargetUserDisplayName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Paragraph1Html { get; set; } = string.Empty;
    public string Paragraph2Html { get; set; } = string.Empty;
    public string DisplayedCompanyName { get; set; } = string.Empty;
    public string FormattedIssueDate { get; set; } = string.Empty;
}

// ---- Holiday Adjustments ----

public sealed class HolidayAdjustmentDto
{
    public int Id { get; set; }
    public DateTime Date { get; set; }
    public string Type { get; set; } = string.Empty; // WorkDay or RestDay
    public string Reason { get; set; } = string.Empty;
}

public sealed class HolidayAdjustmentListResponse : AiurResponse
{
    public List<HolidayAdjustmentDto> Adjustments { get; set; } = [];
}

public sealed class HolidayAdjustmentDetailResponse : AiurResponse
{
    public HolidayAdjustmentDto Adjustment { get; set; } = new();
}

public sealed class HolidayCalendarResponse : AiurResponse
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public List<string> NonWorkingDates { get; set; } = [];
    public List<HolidayAdjustmentDto> Adjustments { get; set; } = [];
}

public sealed class ToggleHolidayDayRequest
{
    public DateTime Date { get; set; }
}

public sealed class ToggleHolidayDayResponse : AiurResponse
{
    public string Date { get; set; } = string.Empty;
    public bool IsNonWorking { get; set; }
    public bool IsAdjusted { get; set; }
    public string? AdjustmentType { get; set; }
}

public sealed class SaveHolidayAdjustmentRequest
{
    public DateTime Date { get; set; }

    [Required]
    [MaxLength(32)]
    public string Type { get; set; } = "WorkDay";

    [Required]
    [MaxLength(500)]
    public string Reason { get; set; } = string.Empty;
}
