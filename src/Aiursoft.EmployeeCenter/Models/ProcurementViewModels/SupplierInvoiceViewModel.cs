using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ProcurementViewModels;

public class SupplierInvoiceViewModel : UiStackLayoutViewModel
{
    public SupplierInvoiceViewModel() => PageTitle = "Supplier invoices";
    public Guid PurchaseOrderId { get; set; }
    public PurchaseOrder? Order { get; set; }
    public IReadOnlyList<SupplierInvoice> Invoices { get; set; } = [];
    public decimal RegisteredAmount => Invoices.Sum(invoice => invoice.GrossAmount);
    public decimal RemainingAmount => Math.Max(0m, (Order?.TotalAmount ?? 0m) - RegisteredAmount);
    public decimal GenuineRegisteredAmount => Invoices.Where(invoice => !invoice.IsUatSimulation).Sum(invoice => invoice.GrossAmount);
    public decimal GenuineRemainingAmount => Math.Max(0m, (Order?.TotalAmount ?? 0m) - GenuineRegisteredAmount);
    public bool CanRegister { get; set; }
    public HashSet<Guid> CorrectableInvoiceIds { get; set; } = [];
    public bool CanSubmitEvidence { get; set; }
    public IReadOnlyList<AttachmentLink> Evidence { get; set; } = [];
    public IReadOnlyList<Attachment> UploadedEvidence { get; set; } = [];
    public IReadOnlyList<Attachment> UnlinkedUploads { get; set; } = [];
    public IReadOnlyList<Attachment> DuplicateUploads { get; set; } = [];
    public Guid? SelectedAttachmentId { get; set; }
    public IReadOnlyList<SupplierInvoicePreparation> Preparations { get; set; } = [];
    public string? UploadUrl { get; set; }
}

public class ConfirmSupplierInvoiceViewModel
{
    public Guid PurchaseOrderId { get; set; }
    public Guid AttachmentId { get; set; }
    public bool ConfirmReviewed { get; set; }
}

public class CorrectSupplierInvoiceNumberViewModel : UiStackLayoutViewModel
{
    public CorrectSupplierInvoiceNumberViewModel() => PageTitle = "更正供应商发票号码";
    public Guid InvoiceId { get; set; }
    public long OrderVersion { get; set; }
    public string OriginalNumber { get; set; } = string.Empty;
    public string NewNumber { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public bool ReviewedOriginal { get; set; }
    public SupplierInvoice? Invoice { get; set; }
}
