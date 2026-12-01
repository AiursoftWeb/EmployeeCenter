using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class ReimbursementDto
{
    public int Id { get; set; }
    public string SubmitterId { get; set; } = string.Empty;
    public string? SubmitterUserName { get; set; }
    public string? SubmitterDisplayName { get; set; }
    public DateTime ExpenseTime { get; set; }
    public DateTime SubmittedAt { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public string? SupportingEmail { get; set; }
    public string? InvoicePath { get; set; }
    public string? InvoiceUrl { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "CNY";
    public string Category { get; set; } = string.Empty;
    public string? InvoiceSourceUrl { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Comment { get; set; }
    public string? ReviewedById { get; set; }
    public string? ReviewedByUserName { get; set; }
    public string? ReviewedByDisplayName { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public bool CanApprove { get; set; }
}

public sealed class ListReimbursementsResponse : AiurResponse
{
    public List<ReimbursementDto> Reimbursements { get; set; } = [];
}

public sealed class ManageReimbursementsResponse : AiurResponse
{
    public List<ReimbursementDto> Pending { get; set; } = [];
    public List<ReimbursementDto> Acknowledged { get; set; } = [];
    public List<ReimbursementDto> History { get; set; } = [];
}

public sealed class ReimbursementResponse : AiurResponse
{
    public ReimbursementDto Reimbursement { get; set; } = new();
}

public sealed class SaveReimbursementRequest
{
    [Required]
    public DateTime ExpenseTime { get; set; }

    [Required]
    [MaxLength(500)]
    public string Purpose { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? SupportingEmail { get; set; }

    [MaxLength(255)]
    public string? InvoicePath { get; set; }

    [Range(0.01, double.MaxValue)]
    public decimal Amount { get; set; }

    [MaxLength(10)]
    public string? Currency { get; set; }

    [Required]
    [MaxLength(50)]
    public string Category { get; set; } = string.Empty;

    [MaxLength(1000)]
    [Url]
    public string? InvoiceSourceUrl { get; set; }

    public bool SaveAsDraft { get; set; }
}

public sealed class ReviewReimbursementRequest
{
    [Required]
    [MaxLength(500)]
    public string Comment { get; set; } = string.Empty;
}
