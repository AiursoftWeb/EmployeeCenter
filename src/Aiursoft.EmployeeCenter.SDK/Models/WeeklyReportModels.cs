using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class WeeklyReportRequirementDto
{
    public int RequirementId { get; set; }
    public string? RequirementTitle { get; set; }
    public int Hours { get; set; }
}

public sealed class WeeklyReportDto
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string? UserDisplayName { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTime WeekStartDate { get; set; }
    public DateTime WeekEndDate { get; set; }
    public DateTime CreateTime { get; set; }
    public List<WeeklyReportRequirementDto> Requirements { get; set; } = [];
}

public sealed class AvailableWeekDto
{
    public DateTime WeekStartDate { get; set; }
    public DateTime WeekEndDate { get; set; }
    public bool AlreadySubmitted { get; set; }
}

public sealed class ListWeeklyReportsResponse : AiurResponse
{
    public int MissingWeeksCount { get; set; }
    public bool CurrentWeekSubmitted { get; set; }
    public bool ForceProjectAssociation { get; set; }
    public List<WeeklyReportDto> Reports { get; set; } = [];
}

public sealed class WeeklyReportResponse : AiurResponse
{
    public bool Appended { get; set; }
    public WeeklyReportDto Report { get; set; } = new();
}

public sealed class AvailableWeeksResponse : AiurResponse
{
    public string UserId { get; set; } = string.Empty;
    public List<AvailableWeekDto> Weeks { get; set; } = [];
}

public sealed class WeeklyReportRequirementInput
{
    [Required]
    public int RequirementId { get; set; }

    [Range(1, 168)]
    public int Hours { get; set; }
}

public sealed class CreateWeeklyReportRequest
{
    [Required]
    public string Content { get; set; } = string.Empty;

    public DateTime? WeekStartDate { get; set; }

    [MaxLength(450)]
    public string? OnBehalfOfUserId { get; set; }

    public List<WeeklyReportRequirementInput> Requirements { get; set; } = [];
}

public sealed class UpdateWeeklyReportRequest
{
    [Required]
    public string Content { get; set; } = string.Empty;

    public List<WeeklyReportRequirementInput> Requirements { get; set; } = [];
}

public sealed class NotepadResponse : AiurResponse
{
    public string Content { get; set; } = string.Empty;
    public DateTime? UpdateTime { get; set; }
}

public sealed class SaveNotepadRequest
{
    public string Content { get; set; } = string.Empty;
}
