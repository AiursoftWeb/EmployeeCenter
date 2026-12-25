using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class InvoiceApplicationLine
{
    [Key]
    public long Id { get; init; }

    public Guid InvoiceApplicationId { get; set; }
    [ForeignKey(nameof(InvoiceApplicationId))]
    public InvoiceApplication? InvoiceApplication { get; set; }

    public int Sequence { get; set; }

    [Required]
    [MaxLength(500)]
    public required string Description { get; set; }

    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TaxRate { get; set; }
    public decimal NetAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal GrossAmount { get; set; }
}
