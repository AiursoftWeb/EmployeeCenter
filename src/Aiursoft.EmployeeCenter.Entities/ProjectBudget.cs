using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ProjectBudget : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public int ProjectId { get; set; }
    [ForeignKey(nameof(ProjectId))] public Project? Project { get; set; }
    public int VersionNumber { get; set; } = 1;
    public decimal Amount { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public ProjectBudgetStatus Status { get; set; } = ProjectBudgetStatus.Draft;
    [MaxLength(500)] public string? Reason { get; set; }
    [MaxLength(255)] public string? CreatedById { get; set; }
    [ForeignKey(nameof(CreatedById))] public User? CreatedBy { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
    public long FinancialVersion { get; set; }
    public ICollection<ProjectBudgetCommitment> Commitments { get; init; } = new List<ProjectBudgetCommitment>();
}
