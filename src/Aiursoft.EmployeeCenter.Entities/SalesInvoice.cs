using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class SalesInvoice : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [MaxLength(100)]
    public required string InvoiceNo { get; set; }

    public Guid SalesContractId { get; set; }
    [ForeignKey(nameof(SalesContractId))]
    public SalesContract? SalesContract { get; set; }

    public Guid InvoiceApplicationId { get; set; }
    [ForeignKey(nameof(InvoiceApplicationId))]
    public InvoiceApplication? InvoiceApplication { get; set; }

    public int SellerCompanyEntityId { get; set; }
    [ForeignKey(nameof(SellerCompanyEntityId))]
    public CompanyEntity? SellerCompanyEntity { get; set; }

    public int CustomerId { get; set; }
    [ForeignKey(nameof(CustomerId))]
    public Customer? Customer { get; set; }

    public DateTime InvoiceDate { get; set; }
    public DateTime DueDate { get; set; }

    [Required]
    [MaxLength(10)]
    public required string Currency { get; set; }

    public decimal NetAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal GrossAmount { get; set; }
    public Guid? IssuedInvoiceAttachmentId { get; set; }
    [ForeignKey(nameof(IssuedInvoiceAttachmentId))] public Attachment? IssuedInvoiceAttachment { get; set; }
    public Guid? IssuedInvoiceDocumentId { get; set; }
    [ForeignKey(nameof(IssuedInvoiceDocumentId))] public InvoiceDocument? IssuedInvoiceDocument { get; set; }
    public SalesInvoiceStatus Status { get; set; } = SalesInvoiceStatus.Issued;

    [MaxLength(255)]
    public string? IssuedById { get; set; }
    [ForeignKey(nameof(IssuedById))]
    public User? IssuedBy { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
    public Receivable? Receivable { get; set; }
}
