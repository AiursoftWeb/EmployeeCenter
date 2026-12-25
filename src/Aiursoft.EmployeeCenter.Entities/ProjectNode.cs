using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ProjectNode : IConcurrencyVersioned
{
    [Key]
    public int Id { get; init; }

    public int ProjectId { get; set; }

    [ForeignKey(nameof(ProjectId))]
    public Project? Project { get; set; }

    public int Sequence { get; set; }

    [Required]
    [MaxLength(200)]
    public required string Name { get; set; }

    [MaxLength(255)]
    public string? OwnerId { get; set; }

    [ForeignKey(nameof(OwnerId))]
    public User? Owner { get; set; }

    public DateTime? PlannedStartDate { get; set; }

    public DateTime? PlannedEndDate { get; set; }

    public DateTime? ActualStartDate { get; set; }

    public DateTime? ActualEndDate { get; set; }

    public decimal ProgressWeight { get; set; }

    public decimal CompletionPercentage { get; set; }

    public ProjectNodeStatus Status { get; set; } = ProjectNodeStatus.NotStarted;

    [MaxLength(500)]
    public string? CompletionCondition { get; set; }

    public long Version { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
}
