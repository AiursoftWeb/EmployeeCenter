using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ExpenseClaimStatusHistory
{
    [Key]
    public long Id { get; init; }

    public Guid ExpenseClaimId { get; set; }

    [ForeignKey(nameof(ExpenseClaimId))]
    public ExpenseClaim? ExpenseClaim { get; set; }

    public ExpenseClaimBusinessStatus? FromStatus { get; set; }

    public ExpenseClaimBusinessStatus ToStatus { get; set; }

    [MaxLength(255)]
    public string? ActorId { get; set; }

    [MaxLength(100)]
    public string? ActorDisplayName { get; set; }

    [MaxLength(500)]
    public string? Reason { get; set; }

    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}
