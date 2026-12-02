using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class LeaveBalanceDto
{
    public int Year { get; set; }
    public decimal AnnualLeavePerYearPolicy { get; set; }
    public decimal AnnualLeaveAllocation { get; set; }
    public decimal CarriedOverAnnualLeave { get; set; }
    public decimal RemainingAnnualLeave { get; set; }
    public decimal CarriedOverRemaining { get; set; }
    public decimal CurrentYearRemaining { get; set; }
    public decimal SickLeaveAllocation { get; set; }
    public decimal RemainingSickLeave { get; set; }
}

public sealed class LeaveApplicationDto
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string? UserDisplayName { get; set; }
    public string LeaveType { get; set; } = string.Empty;
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal TotalDays { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsPending { get; set; }
    public bool IsApproved { get; set; }
    public bool IsWithdrawn { get; set; }
    public DateTime SubmittedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public DateTime? WithdrawnAt { get; set; }
    public string? ReviewedById { get; set; }
    public string? ReviewedByDisplayName { get; set; }
}

public sealed class MyLeavesResponse : AiurResponse
{
    public LeaveBalanceDto Balance { get; set; } = new();
    public int PendingCount { get; set; }
    public List<LeaveApplicationDto> History { get; set; } = [];
}

public sealed class LeaveApplicationResponse : AiurResponse
{
    public LeaveApplicationDto Leave { get; set; } = new();
}

public sealed class IncomingLeavesResponse : AiurResponse
{
    public bool ShowAll { get; set; }
    public bool CanApproveAnyLeave { get; set; }
    public int ApprovedThisMonth { get; set; }
    public int RejectedThisMonth { get; set; }
    public int CurrentlyOnLeaveCount { get; set; }
    public List<LeaveApplicationDto> Pending { get; set; } = [];
    public List<LeaveApplicationDto> History { get; set; } = [];
}

public sealed class TeamCalendarResponse : AiurResponse
{
    public List<LeaveApplicationDto> TeamLeaves { get; set; } = [];
    public List<LeaveApplicationDto> SearchedUserLeaves { get; set; } = [];
}

public sealed class HolidaysResponse : AiurResponse
{
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public List<string> Holidays { get; set; } = [];
}

public sealed class ApplyLeaveRequest
{
    [Required]
    [MaxLength(32)]
    public string LeaveType { get; set; } = "AnnualLeave";

    [Required]
    public DateTime StartDate { get; set; }

    [Required]
    public DateTime EndDate { get; set; }

    [Required]
    [MaxLength(500)]
    public string Reason { get; set; } = string.Empty;
}

public sealed class ReviewLeaveRequest
{
    public bool Approved { get; set; }
}
