using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class SalesContract : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [MaxLength(50)]
    public required string ContractNo { get; set; }

    [Required]
    [MaxLength(200)]
    public required string Name { get; set; }

    public int ProjectId { get; set; }
    [ForeignKey(nameof(ProjectId))]
    public Project? Project { get; set; }

    public int SellerCompanyEntityId { get; set; }
    [ForeignKey(nameof(SellerCompanyEntityId))]
    public CompanyEntity? SellerCompanyEntity { get; set; }

    public int CustomerId { get; set; }
    [ForeignKey(nameof(CustomerId))]
    public Customer? Customer { get; set; }

    public int? ArchiveContractId { get; set; }
    [ForeignKey(nameof(ArchiveContractId))]
    public Contract? ArchiveContract { get; set; }

    [Required]
    [MaxLength(10)]
    public string Currency { get; set; } = "CNY";

    public decimal ContractAmount { get; set; }
    public decimal TaxRate { get; set; }
    public bool TaxIncluded { get; set; } = true;

    [MaxLength(200)]
    public string? InvoiceTitle { get; set; }

    [MaxLength(1000)]
    public string? PaymentTerms { get; set; }

    public DateTime SignedAt { get; set; }
    public DateTime? EffectiveUntil { get; set; }
    public SalesContractStatus Status { get; set; } = SalesContractStatus.Draft;

    [MaxLength(255)]
    public string? OwnerId { get; set; }
    [ForeignKey(nameof(OwnerId))]
    public User? Owner { get; set; }

    [MaxLength(255)]
    public string? CreatedById { get; set; }
    [ForeignKey(nameof(CreatedById))]
    public User? CreatedBy { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
    public long FinancialVersion { get; set; }

    public ICollection<InvoicePlan> InvoicePlans { get; init; } = new List<InvoicePlan>();
    public ICollection<InvoiceApplication> InvoiceApplications { get; init; } = new List<InvoiceApplication>();
    public ICollection<SalesInvoice> SalesInvoices { get; init; } = new List<SalesInvoice>();
}
