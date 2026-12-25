using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class Receivable : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid SalesInvoiceId { get; set; }
    [ForeignKey(nameof(SalesInvoiceId))]
    public SalesInvoice? SalesInvoice { get; set; }

    public int ProjectId { get; set; }
    [ForeignKey(nameof(ProjectId))]
    public Project? Project { get; set; }

    public int CustomerId { get; set; }
    [ForeignKey(nameof(CustomerId))]
    public Customer? Customer { get; set; }

    [Required]
    [MaxLength(10)]
    public required string Currency { get; set; }

    public decimal OriginalAmount { get; set; }
    public decimal SettledAmount { get; set; }
    public DateTime DueDate { get; set; }
    public ReceivableStatus Status { get; set; } = ReceivableStatus.Open;
    [MaxLength(100)] public string? LegacySource { get; set; }
    [MaxLength(100)] public string? LegacyId { get; set; }
    [MaxLength(4000)] public string? LegacyMigrationMetadataJson { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
}
