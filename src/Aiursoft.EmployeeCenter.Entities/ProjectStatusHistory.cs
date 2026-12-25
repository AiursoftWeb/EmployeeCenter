using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ProjectStatusHistory
{
    [Key]
    public long Id { get; init; }

    public int ProjectId { get; set; }

    [ForeignKey(nameof(ProjectId))]
    public Project? Project { get; set; }

    public ProjectStatus? FromStatus { get; set; }

    public ProjectStatus ToStatus { get; set; }

    [MaxLength(255)]
    public string? ChangedById { get; set; }

    [ForeignKey(nameof(ChangedById))]
    public User? ChangedBy { get; set; }

    [MaxLength(100)]
    public string? ChangedByDisplayName { get; set; }

    [MaxLength(500)]
    public string? Reason { get; set; }

    public DateTime ChangedAt { get; init; } = DateTime.UtcNow;
}
