using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class Project : IConcurrencyVersioned
{
    [Key]
    public int Id { get; init; }

    [Required]
    [MaxLength(30)]
    public required string Code { get; set; }

    [Required]
    [MaxLength(200)]
    public required string Name { get; set; }

    public ProjectType Type { get; set; }

    public ProjectStatus Status { get; set; } = ProjectStatus.Draft;

    public int CustomerId { get; set; }

    [ForeignKey(nameof(CustomerId))]
    public Customer? Customer { get; set; }

    public int? OwningCompanyEntityId { get; set; }

    [ForeignKey(nameof(OwningCompanyEntityId))]
    public CompanyEntity? OwningCompanyEntity { get; set; }

    [MaxLength(255)]
    public string? ManagerId { get; set; }

    [ForeignKey(nameof(ManagerId))]
    public User? Manager { get; set; }

    [MaxLength(255)]
    public string? CreatedById { get; set; }

    [ForeignKey(nameof(CreatedById))]
    public User? CreatedBy { get; set; }

    [MaxLength(10)]
    public string Currency { get; set; } = "CNY";

    public decimal BudgetAmount { get; set; }

    public DateTime? PlannedStartDate { get; set; }

    public DateTime? PlannedEndDate { get; set; }

    public DateTime? ActualEndDate { get; set; }

    public string? Description { get; set; }

    public long Version { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;

    public CostObject? CostObject { get; set; }

    public ICollection<ProjectMember> Members { get; init; } = new List<ProjectMember>();

    public ICollection<ProjectNode> Nodes { get; init; } = new List<ProjectNode>();

    public ICollection<ProjectStatusHistory> StatusHistory { get; init; } = new List<ProjectStatusHistory>();

    public ICollection<Requirement> Requirements { get; init; } = new List<Requirement>();
}
