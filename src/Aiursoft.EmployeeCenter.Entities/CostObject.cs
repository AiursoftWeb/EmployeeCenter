using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class CostObject : IConcurrencyVersioned
{
    [Key]
    public int Id { get; init; }

    [Required]
    [MaxLength(30)]
    public required string Code { get; set; }

    [Required]
    [MaxLength(200)]
    public required string Name { get; set; }

    public CostObjectKind Kind { get; set; } = CostObjectKind.Project;

    public int? CompanyEntityId { get; set; }

    [ForeignKey(nameof(CompanyEntityId))]
    public CompanyEntity? CompanyEntity { get; set; }

    [MaxLength(10)]
    public string Currency { get; set; } = "CNY";

    public bool IsActive { get; set; } = true;

    public int? ProjectId { get; set; }

    [ForeignKey(nameof(ProjectId))]
    public Project? Project { get; set; }

    public long Version { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
}
