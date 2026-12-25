using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Documents;

public class AttachmentAccessService(
    EmployeeCenterDbContext dbContext,
    ProjectQueryService projectQueryService) : IScopedDependency
{
    public async Task<bool> CanReadOwnerAsync(
        AttachmentOwnerType ownerType,
        string ownerId,
        User user,
        AttachmentAccessContext access,
        CancellationToken cancellationToken = default)
    {
        return ownerType switch
        {
            AttachmentOwnerType.Project when int.TryParse(ownerId, out var projectId) =>
                await projectQueryService.CanAccessAsync(
                    projectId,
                    user.Id,
                    access.CanViewAllProjects || access.CanAdministerProjects,
                    cancellationToken),
            AttachmentOwnerType.Requirement when int.TryParse(ownerId, out var requirementId) =>
                await CanReadRequirementAsync(requirementId, user.Id, access, cancellationToken),
            AttachmentOwnerType.Customer when int.TryParse(ownerId, out var customerId) =>
                access.CanManageCustomers &&
                await dbContext.Customers.AsNoTracking().AnyAsync(customer => customer.Id == customerId, cancellationToken),
            AttachmentOwnerType.ExpenseClaim when Guid.TryParse(ownerId, out var claimId) =>
                await CanReadExpenseClaimAsync(claimId, user.Id, access, cancellationToken),
            AttachmentOwnerType.SalesContract when Guid.TryParse(ownerId, out var contractId) =>
                await CanReadSalesContractAsync(contractId, user.Id, access, cancellationToken),
            AttachmentOwnerType.InvoiceApplication when Guid.TryParse(ownerId, out var applicationId) =>
                await CanReadInvoiceApplicationAsync(applicationId, user.Id, access, cancellationToken),
            AttachmentOwnerType.SalesInvoice when Guid.TryParse(ownerId, out var invoiceId) =>
                await CanReadSalesInvoiceAsync(invoiceId, user.Id, access, cancellationToken),
            AttachmentOwnerType.PurchaseContract when Guid.TryParse(ownerId, out var purchaseContractId) =>
                await CanReadPurchaseContractAsync(purchaseContractId, user.Id, access, cancellationToken),
            AttachmentOwnerType.PurchaseOrder when Guid.TryParse(ownerId, out var purchaseOrderId) =>
                await CanReadPurchaseOrderAsync(purchaseOrderId, user.Id, access, cancellationToken),
            AttachmentOwnerType.DeliveryAcceptance when Guid.TryParse(ownerId, out var acceptanceId) =>
                await CanReadDeliveryAcceptanceAsync(acceptanceId, user.Id, access, cancellationToken),
            AttachmentOwnerType.Receipt when Guid.TryParse(ownerId, out var receiptId) =>
                access.CanViewReceipts && await dbContext.Receipts.AsNoTracking().AnyAsync(receipt => receipt.Id == receiptId, cancellationToken),
            AttachmentOwnerType.Receivable when Guid.TryParse(ownerId, out var receivableId) =>
                access.CanViewReceipts && await dbContext.Receivables.AsNoTracking().AnyAsync(receivable => receivable.Id == receivableId, cancellationToken),
            _ => false
        };
    }

    public async Task<bool> CanLinkOwnerAsync(
        AttachmentOwnerType ownerType,
        string ownerId,
        User user,
        AttachmentAccessContext access,
        CancellationToken cancellationToken = default)
    {
        return ownerType switch
        {
            AttachmentOwnerType.Project when int.TryParse(ownerId, out var projectId) =>
                await dbContext.Projects.AsNoTracking().AnyAsync(project =>
                    project.Id == projectId &&
                    (access.CanAdministerProjects || project.CreatedById == user.Id || project.ManagerId == user.Id),
                    cancellationToken),
            AttachmentOwnerType.Requirement when int.TryParse(ownerId, out var requirementId) =>
                await dbContext.Requirements.AsNoTracking().AnyAsync(requirement =>
                    requirement.Id == requirementId &&
                    (access.CanApproveRequirements || requirement.SubmitterId == user.Id),
                    cancellationToken),
            AttachmentOwnerType.Customer when int.TryParse(ownerId, out var customerId) =>
                access.CanManageCustomers &&
                await dbContext.Customers.AsNoTracking().AnyAsync(customer => customer.Id == customerId, cancellationToken),
            AttachmentOwnerType.ExpenseClaim when Guid.TryParse(ownerId, out var claimId) =>
                await dbContext.ExpenseClaims.AsNoTracking().AnyAsync(claim =>
                    claim.Id == claimId &&
                    claim.SubmitterId == user.Id &&
                    (claim.BusinessStatus == ExpenseClaimBusinessStatus.Draft ||
                     claim.BusinessStatus == ExpenseClaimBusinessStatus.Returned ||
                     claim.BusinessStatus == ExpenseClaimBusinessStatus.Withdrawn),
                    cancellationToken),
            AttachmentOwnerType.SalesContract when Guid.TryParse(ownerId, out var contractId) =>
                access.CanManageSalesContracts &&
                await dbContext.SalesContracts.AsNoTracking().AnyAsync(contract => contract.Id == contractId, cancellationToken),
            AttachmentOwnerType.InvoiceApplication when Guid.TryParse(ownerId, out var applicationId) =>
                await dbContext.InvoiceApplications.AsNoTracking().AnyAsync(application =>
                    application.Id == applicationId &&
                    ((application.ApplicantId == user.Id &&
                      (application.BusinessStatus == InvoiceApplicationBusinessStatus.Draft ||
                       application.BusinessStatus == InvoiceApplicationBusinessStatus.Returned)) ||
                     (access.CanIssueSalesInvoices &&
                      (application.BusinessStatus == InvoiceApplicationBusinessStatus.Approved ||
                       application.BusinessStatus == InvoiceApplicationBusinessStatus.PartiallyIssued))),
                    cancellationToken),
            AttachmentOwnerType.SalesInvoice when Guid.TryParse(ownerId, out var invoiceId) =>
                access.CanIssueSalesInvoices && await dbContext.SalesInvoices.AsNoTracking()
                    .AnyAsync(invoice => invoice.Id == invoiceId, cancellationToken),
            AttachmentOwnerType.PurchaseContract when Guid.TryParse(ownerId, out var purchaseContractId) =>
                access.CanCreatePurchaseContracts && await dbContext.PurchaseContracts.AsNoTracking()
                    .AnyAsync(contract => contract.Id == purchaseContractId && contract.Status == PurchaseContractStatus.Draft &&
                        contract.ConfirmationAssigneeId == null && (!contract.UsesDutyWorkflow || contract.DutyStage == ProcurementDutyStage.Draft || contract.DutyStage == ProcurementDutyStage.Returned) && contract.CreatedById == user.Id && contract.Project!.ManagerId == user.Id, cancellationToken),
            AttachmentOwnerType.PurchaseOrder when Guid.TryParse(ownerId, out var purchaseOrderId) =>
                await dbContext.PurchaseOrders.AsNoTracking().AnyAsync(order =>
                    order.Id == purchaseOrderId && order.RequestedById == user.Id &&
                    (order.BusinessStatus == PurchaseOrderBusinessStatus.Draft || order.BusinessStatus == PurchaseOrderBusinessStatus.Returned), cancellationToken),
            AttachmentOwnerType.DeliveryAcceptance when Guid.TryParse(ownerId, out var acceptanceId) =>
                await dbContext.DeliveryAcceptances.AsNoTracking()
                    .AnyAsync(acceptance => acceptance.Id == acceptanceId &&
                        (access.CanAcceptDeliveries ||
                         (acceptance.SubmittedById == user.Id &&
                          (acceptance.Status == DeliveryAcceptanceStatus.Draft ||
                           acceptance.Status == DeliveryAcceptanceStatus.Returned))), cancellationToken),
            AttachmentOwnerType.Receipt when Guid.TryParse(ownerId, out var receiptId) =>
                access.CanManageReceipts && await dbContext.Receipts.AsNoTracking().AnyAsync(receipt => receipt.Id == receiptId, cancellationToken),
            AttachmentOwnerType.Receivable when Guid.TryParse(ownerId, out var receivableId) =>
                access.CanManageReceipts && await dbContext.Receivables.AsNoTracking().AnyAsync(receivable => receivable.Id == receivableId, cancellationToken),
            _ => false
        };
    }

    public async Task<bool> OwnerExistsAsync(
        AttachmentOwnerType ownerType,
        string ownerId,
        CancellationToken cancellationToken = default) =>
        ownerType switch
        {
            AttachmentOwnerType.Project when int.TryParse(ownerId, out var projectId) =>
                await dbContext.Projects.AnyAsync(project => project.Id == projectId, cancellationToken),
            AttachmentOwnerType.Customer when int.TryParse(ownerId, out var customerId) =>
                await dbContext.Customers.AnyAsync(customer => customer.Id == customerId, cancellationToken),
            AttachmentOwnerType.Requirement when int.TryParse(ownerId, out var requirementId) =>
                await dbContext.Requirements.AnyAsync(requirement => requirement.Id == requirementId, cancellationToken),
            AttachmentOwnerType.ExpenseClaim when Guid.TryParse(ownerId, out var claimId) =>
                await dbContext.ExpenseClaims.AnyAsync(claim => claim.Id == claimId, cancellationToken),
            AttachmentOwnerType.SalesContract when Guid.TryParse(ownerId, out var contractId) =>
                await dbContext.SalesContracts.AnyAsync(contract => contract.Id == contractId, cancellationToken),
            AttachmentOwnerType.InvoiceApplication when Guid.TryParse(ownerId, out var applicationId) =>
                await dbContext.InvoiceApplications.AnyAsync(application => application.Id == applicationId, cancellationToken),
            AttachmentOwnerType.SalesInvoice when Guid.TryParse(ownerId, out var invoiceId) =>
                await dbContext.SalesInvoices.AnyAsync(invoice => invoice.Id == invoiceId, cancellationToken),
            AttachmentOwnerType.PurchaseContract when Guid.TryParse(ownerId, out var purchaseContractId) =>
                await dbContext.PurchaseContracts.AnyAsync(contract => contract.Id == purchaseContractId, cancellationToken),
            AttachmentOwnerType.PurchaseOrder when Guid.TryParse(ownerId, out var purchaseOrderId) =>
                await dbContext.PurchaseOrders.AnyAsync(order => order.Id == purchaseOrderId, cancellationToken),
            AttachmentOwnerType.DeliveryAcceptance when Guid.TryParse(ownerId, out var acceptanceId) =>
                await dbContext.DeliveryAcceptances.AnyAsync(acceptance => acceptance.Id == acceptanceId, cancellationToken),
            AttachmentOwnerType.Receipt when Guid.TryParse(ownerId, out var receiptId) =>
                await dbContext.Receipts.AnyAsync(receipt => receipt.Id == receiptId, cancellationToken),
            AttachmentOwnerType.Receivable when Guid.TryParse(ownerId, out var receivableId) =>
                await dbContext.Receivables.AnyAsync(receivable => receivable.Id == receivableId, cancellationToken),
            _ => false
        };

    private async Task<bool> CanReadRequirementAsync(
        int requirementId,
        string userId,
        AttachmentAccessContext access,
        CancellationToken cancellationToken)
    {
        var requirement = await dbContext.Requirements.AsNoTracking()
            .Where(item => item.Id == requirementId)
            .Select(item => new { item.SubmitterId, item.Status, item.ProjectId })
            .SingleOrDefaultAsync(cancellationToken);
        if (requirement == null)
        {
            return false;
        }
        if (requirement.SubmitterId == userId || access.CanApproveRequirements)
        {
            return true;
        }
        if (requirement.Status == RequirementStatus.Approved && !requirement.ProjectId.HasValue)
        {
            return true;
        }
        return requirement.ProjectId.HasValue && await projectQueryService.CanAccessAsync(
            requirement.ProjectId.Value,
            userId,
            access.CanViewAllProjects || access.CanAdministerProjects,
            cancellationToken);
    }

    private Task<bool> CanReadSalesContractAsync(
        Guid contractId,
        string userId,
        AttachmentAccessContext access,
        CancellationToken cancellationToken) =>
        dbContext.SalesContracts.AsNoTracking().AnyAsync(contract =>
            contract.Id == contractId &&
            (access.CanManageSalesContracts ||
             contract.OwnerId == userId ||
             contract.Project!.CreatedById == userId ||
             contract.Project.ManagerId == userId ||
             contract.Project.Members.Any(member => member.UserId == userId && member.IsActive)),
            cancellationToken);

    private Task<bool> CanReadInvoiceApplicationAsync(
        Guid applicationId,
        string userId,
        AttachmentAccessContext access,
        CancellationToken cancellationToken) =>
        dbContext.InvoiceApplications.AsNoTracking().AnyAsync(application =>
            application.Id == applicationId &&
            (application.ApplicantId == userId ||
             application.ApprovalTasks.Any(task => task.AssigneeUserId == userId || task.ActedById == userId) ||
             (access.CanApproveInvoiceApplications &&
              (application.BusinessStatus == InvoiceApplicationBusinessStatus.FinanceReview ||
               application.BusinessStatus == InvoiceApplicationBusinessStatus.Approved ||
               application.BusinessStatus == InvoiceApplicationBusinessStatus.PartiallyIssued ||
               application.BusinessStatus == InvoiceApplicationBusinessStatus.Issued)) ||
             (access.CanIssueSalesInvoices &&
              (application.BusinessStatus == InvoiceApplicationBusinessStatus.Approved ||
               application.BusinessStatus == InvoiceApplicationBusinessStatus.PartiallyIssued ||
               application.BusinessStatus == InvoiceApplicationBusinessStatus.Issued))),
            cancellationToken);

    private Task<bool> CanReadSalesInvoiceAsync(
        Guid invoiceId,
        string userId,
        AttachmentAccessContext access,
        CancellationToken cancellationToken) =>
        dbContext.SalesInvoices.AsNoTracking().AnyAsync(invoice =>
            invoice.Id == invoiceId &&
            (invoice.InvoiceApplication!.ApplicantId == userId ||
             invoice.InvoiceApplication.ApprovalTasks.Any(task => task.AssigneeUserId == userId || task.ActedById == userId) ||
             access.CanApproveInvoiceApplications || access.CanIssueSalesInvoices),
            cancellationToken);

    private Task<bool> CanReadPurchaseContractAsync(
        Guid contractId,
        string userId,
        AttachmentAccessContext access,
        CancellationToken cancellationToken)
    {
        var duties = Aiursoft.EmployeeCenter.Services.Procurement.PurchaseContractAccess.ReadableDutyContracts(dbContext, userId);
        return dbContext.PurchaseContracts.AsNoTracking().AnyAsync(contract =>
            contract.Id == contractId && (!contract.UsesDutyWorkflow || duties.Any(c => c.Id == contract.Id)) &&
            (duties.Any(c => c.Id == contract.Id) || access.CanManagePurchaseContracts ||
             contract.CreatedById == userId ||
             contract.Project!.CreatedById == userId ||
             contract.Project.ManagerId == userId ||
             contract.Project.Members.Any(member => member.UserId == userId && member.IsActive)),
            cancellationToken);

    }

    private Task<bool> CanReadPurchaseOrderAsync(Guid orderId, string userId, AttachmentAccessContext access,
        CancellationToken cancellationToken) =>
        ReadablePurchaseOrders(userId, access).AnyAsync(order => order.Id == orderId, cancellationToken);

    public IQueryable<PurchaseOrder> ReadablePurchaseOrders(string userId, AttachmentAccessContext access) =>
        dbContext.PurchaseOrders.AsNoTracking().Where(order =>
            (order.RequestedById == userId ||
             (access.CanExecuteProcurement && order.ApprovalTasks.Any(task =>
                 task.StepType == PurchaseOrderApprovalStepType.Procurement && task.RequiredPermission == "CanExecuteProcurement" &&
                 task.Status == PurchaseOrderApprovalTaskStatus.Pending)) ||
             order.ApprovalTasks.Any(task => task.AssigneeUserId == userId || task.ActedById == userId) ||
             (access.CanApprovePurchaseOrders &&
              (order.BusinessStatus == PurchaseOrderBusinessStatus.FinanceReview ||
               order.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
               order.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
               order.BusinessStatus == PurchaseOrderBusinessStatus.Accepted)) ||
             (access.CanAcceptDeliveries &&
              (order.BusinessStatus == PurchaseOrderBusinessStatus.Approved ||
               order.BusinessStatus == PurchaseOrderBusinessStatus.PartiallyAccepted ||
               order.BusinessStatus == PurchaseOrderBusinessStatus.Accepted))));

    private Task<bool> CanReadDeliveryAcceptanceAsync(
        Guid acceptanceId,
        string userId,
        AttachmentAccessContext access,
        CancellationToken cancellationToken) =>
        dbContext.DeliveryAcceptances.AsNoTracking().AnyAsync(acceptance =>
            acceptance.Id == acceptanceId &&
            (acceptance.PurchaseOrder!.RequestedById == userId ||
             acceptance.SubmittedById == userId ||
             acceptance.AcceptedById == userId ||
             acceptance.ApprovalTasks.Any(task => task.AssigneeUserId == userId || task.ActedById == userId) ||
             acceptance.PurchaseOrder.ApprovalTasks.Any(task => task.AssigneeUserId == userId || task.ActedById == userId) ||
             access.CanAcceptDeliveries || access.CanViewPayables),
            cancellationToken);

    private Task<bool> CanReadExpenseClaimAsync(
        Guid claimId,
        string userId,
        AttachmentAccessContext access,
        CancellationToken cancellationToken) =>
        dbContext.ExpenseClaims.AsNoTracking().AnyAsync(claim =>
            claim.Id == claimId &&
            (claim.SubmitterId == userId ||
             claim.ApprovalTasks.Any(task => task.AssigneeUserId == userId) ||
             claim.ApprovalTasks.Any(task =>
                 task.StepType == ExpenseApprovalStepType.Finance && task.ActedById == userId) ||
             (access.CanApproveExpenseClaims &&
              (claim.BusinessStatus == ExpenseClaimBusinessStatus.FinanceReview ||
               claim.BusinessStatus == ExpenseClaimBusinessStatus.PaymentPending ||
               claim.BusinessStatus == ExpenseClaimBusinessStatus.Paid)) ||
             (access.CanExecutePayments &&
              (claim.BusinessStatus == ExpenseClaimBusinessStatus.PaymentPending ||
               claim.BusinessStatus == ExpenseClaimBusinessStatus.Paid))),
            cancellationToken);
}
