namespace Aiursoft.EmployeeCenter.Services.Documents;

public sealed record AttachmentAccessContext(
    bool CanViewAllProjects = false,
    bool CanAdministerProjects = false,
    bool CanManageCustomers = false,
    bool CanApproveRequirements = false,
    bool CanApproveExpenseClaims = false,
    bool CanExecutePayments = false,
    bool CanManageSalesContracts = false,
    bool CanApproveInvoiceApplications = false,
    bool CanIssueSalesInvoices = false,
    bool CanManagePurchaseContracts = false,
    bool CanApprovePurchaseOrders = false,
    bool CanAcceptDeliveries = false,
    bool CanViewPayables = false,
    bool CanViewReceipts = false,
    bool CanManageReceipts = false,
    bool CanCreatePurchaseContracts = false,
    bool CanExecuteProcurement = false);
