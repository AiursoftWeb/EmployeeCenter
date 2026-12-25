using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class InvoiceApprovalTask : IConcurrencyVersioned
{
    [Key]
    public long Id { get; init; }

    public Guid InvoiceApplicationId { get; set; }
    [ForeignKey(nameof(InvoiceApplicationId))]
    public InvoiceApplication? InvoiceApplication { get; set; }

    public int Attempt { get; set; } = 1;
    public InvoiceApprovalStepType StepType { get; set; }
    public int Sequence { get; set; }

    [MaxLength(255)]
    public string? AssigneeUserId { get; set; }
    [ForeignKey(nameof(AssigneeUserId))]
    public User? AssigneeUser { get; set; }

    [MaxLength(100)]
    public string? AssigneeDisplayName { get; set; }

    [MaxLength(100)]
    public string? RequiredPermission { get; set; }

    public InvoiceApprovalTaskStatus Status { get; set; } = InvoiceApprovalTaskStatus.Waiting;

    [MaxLength(255)]
    public string? ActedById { get; set; }
    [ForeignKey(nameof(ActedById))]
    public User? ActedBy { get; set; }

    [MaxLength(100)]
    public string? ActedByDisplayName { get; set; }

    [MaxLength(500)]
    public string? Comment { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime? ActedAt { get; set; }
    public long Version { get; set; }
}
