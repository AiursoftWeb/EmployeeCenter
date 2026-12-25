using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class InvoicePlan : IConcurrencyVersioned
{
    [Key]
    public long Id { get; init; }

    public Guid SalesContractId { get; set; }
    [ForeignKey(nameof(SalesContractId))]
    public SalesContract? SalesContract { get; set; }

    public int Sequence { get; set; }

    [Required]
    [MaxLength(200)]
    public required string StageName { get; set; }

    public int? ProjectNodeId { get; set; }
    [ForeignKey(nameof(ProjectNodeId))]
    public ProjectNode? ProjectNode { get; set; }

    public decimal PlannedAmount { get; set; }
    public DateTime PlannedInvoiceDate { get; set; }
    public DateTime? ExpectedReceiptDate { get; set; }

    [MaxLength(500)]
    public string? TriggerDescription { get; set; }

    public InvoicePlanStatus Status { get; set; } = InvoicePlanStatus.Draft;
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }

    public ICollection<InvoiceApplication> InvoiceApplications { get; init; } = new List<InvoiceApplication>();
}
