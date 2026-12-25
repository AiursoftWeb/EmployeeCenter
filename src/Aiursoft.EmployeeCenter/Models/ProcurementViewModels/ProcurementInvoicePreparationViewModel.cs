using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ProcurementViewModels;

public class ProcurementInvoicePreparationViewModel : UiStackLayoutViewModel
{
    public ProcurementInvoicePreparationViewModel() => PageTitle = "Prepare supplier invoice";
    public PurchaseOrder? Order { get; set; }
    public IReadOnlyList<PurchaseOrder> AvailableOrders { get; set; } = [];
    public IReadOnlyList<SupplierInvoicePreparation> Preparations { get; set; } = [];
    public IReadOnlyList<SupplierInvoice> ConfirmedInvoices { get; set; } = [];
    public IReadOnlyList<Attachment> AvailableEvidence { get; set; } = [];
    public IReadOnlyList<Attachment> WithdrawnEvidence { get; set; } = [];
    public string? InvoiceUploadUrl { get; set; }

    public IReadOnlyList<SupplierInvoiceExtraction> Extractions { get; set; } = [];
    public Guid PurchaseOrderId { get; set; }
    [Required] public Guid AttachmentId { get; set; }
    [Required, MaxLength(100)] public string InvoiceNumber { get; set; } = string.Empty;
    [Required] public DateTime IssueDate { get; set; } = DateTime.UtcNow.Date;
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)]
    public decimal GrossAmount { get; set; }
    public bool IsUatSimulation { get; set; }
}
