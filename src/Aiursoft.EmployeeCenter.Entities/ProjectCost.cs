using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ProjectCost : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public int ProjectId { get; set; }
    [ForeignKey(nameof(ProjectId))] public Project? Project { get; set; }
    public int CostObjectId { get; set; }
    [ForeignKey(nameof(CostObjectId))] public CostObject? CostObject { get; set; }
    public ProjectCostSourceType SourceType { get; set; }
    [Required, MaxLength(100)] public required string SourceId { get; set; }
    [Required, MaxLength(100)] public required string SourceLineId { get; set; }
    public decimal Amount { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public decimal BaseAmount { get; set; }
    [Required, MaxLength(10)] public required string BaseCurrency { get; set; }
    public decimal ExchangeRate { get; set; } = 1;
    public DateTime CostDate { get; set; }
    public ProjectCostStatus Status { get; set; } = ProjectCostStatus.Committed;
    public Guid? ReversalOfId { get; set; }
    [ForeignKey(nameof(ReversalOfId))] public ProjectCost? ReversalOf { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
}
