using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ProjectBudgetCommitment : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ProjectBudgetId { get; set; }
    [ForeignKey(nameof(ProjectBudgetId))] public ProjectBudget? ProjectBudget { get; set; }
    [Required, MaxLength(50)] public required string SourceType { get; set; }
    [Required, MaxLength(100)] public required string SourceId { get; set; }
    [Required, MaxLength(100)] public required string SourceLineId { get; set; }
    public decimal Amount { get; set; }
    public BudgetCommitmentStatus Status { get; set; } = BudgetCommitmentStatus.Active;
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime? ReleasedAt { get; set; }
    public long Version { get; set; }
}
