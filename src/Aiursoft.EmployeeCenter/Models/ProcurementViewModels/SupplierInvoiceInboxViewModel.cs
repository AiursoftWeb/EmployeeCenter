using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ProcurementViewModels;

public class SupplierInvoiceInboxViewModel : UiStackLayoutViewModel
{
    public SupplierInvoiceInboxViewModel() => PageTitle = "Supplier invoices to register";
    public List<PurchaseOrder> Orders { get; set; } = new();
    public Dictionary<Guid, decimal> RegisteredAmounts { get; set; } = new();
}
