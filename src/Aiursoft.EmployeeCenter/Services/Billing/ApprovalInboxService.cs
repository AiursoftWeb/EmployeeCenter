using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Billing;

public class ApprovalInboxService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public IQueryable<InvoiceApprovalTask> GetActionableBillingTasks(
        string userId,
        bool canApproveFinance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        return dbContext.InvoiceApprovalTasks
            .AsNoTracking()
            .Where(task => task.Status == InvoiceApprovalTaskStatus.Pending &&
                ((task.StepType == InvoiceApprovalStepType.ProjectManager && task.AssigneeUserId == userId) ||
                 (task.StepType == InvoiceApprovalStepType.Finance && canApproveFinance &&
                  task.RequiredPermission == AppPermissionNames.CanApproveInvoiceApplications)) &&
                task.InvoiceApplication != null && task.InvoiceApplication.ApplicantId != userId);
    }

    public Task<List<InvoiceApprovalTask>> GetActionableBillingTasksAsync(
        string userId,
        bool canApproveFinance,
        CancellationToken cancellationToken = default) =>
        GetActionableBillingTasks(userId, canApproveFinance)
            .Include(task => task.InvoiceApplication)!
                .ThenInclude(application => application!.SalesContract)
            .OrderBy(task => task.CreationTime)
            .ThenBy(task => task.Id)
            .ToListAsync(cancellationToken);

    public IQueryable<InvoiceApplication> GetPendingIssuedInvoiceAcknowledgements(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.InvoiceApplications.AsNoTracking().Where(application =>
            application.ApplicantId == userId &&
            application.BusinessStatus == InvoiceApplicationBusinessStatus.Issued &&
            !application.IssuedInvoiceAcknowledgedAt.HasValue);
    }

    public Task<int> GetActionableBillingCountAsync(
        string userId,
        bool canApproveFinance,
        CancellationToken cancellationToken = default) =>
        GetActionableBillingTasks(userId, canApproveFinance).CountAsync(cancellationToken);

    public Task<List<InvoiceApprovalTask>> GetBillingApprovalHistoryAsync(
        string userId,
        bool canApproveFinance,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.InvoiceApprovalTasks.AsNoTracking()
            .Include(task => task.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)
            .Where(task => task.Status == InvoiceApprovalTaskStatus.Approved ||
                           task.Status == InvoiceApprovalTaskStatus.Returned ||
                           task.Status == InvoiceApprovalTaskStatus.Rejected ||
                           task.Status == InvoiceApprovalTaskStatus.Cancelled)
            .Where(task => task.InvoiceApplication != null && task.InvoiceApplication.ApplicantId != userId)
            .Where(task =>
                (task.StepType == InvoiceApprovalStepType.ProjectManager && (task.AssigneeUserId == userId || task.ActedById == userId)) ||
                (task.StepType == InvoiceApprovalStepType.Finance && canApproveFinance && task.ActedById == userId &&
                 task.RequiredPermission == AppPermissionNames.CanApproveInvoiceApplications))
            .OrderByDescending(task => task.ActedAt ?? task.CreationTime)
            .ThenByDescending(task => task.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<int> GetPendingIssuedInvoiceAcknowledgementCountAsync(
        string userId,
        CancellationToken cancellationToken = default) =>
        GetPendingIssuedInvoiceAcknowledgements(userId).CountAsync(cancellationToken);

    public Task<Guid?> GetAuthorizedApplicationIdForTaskAsync(
        long taskId,
        string userId,
        bool canApproveFinance,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return dbContext.InvoiceApprovalTasks.AsNoTracking()
            .Where(task => task.Id == taskId &&
                ((task.StepType == InvoiceApprovalStepType.ProjectManager && task.AssigneeUserId == userId) ||
                 (task.StepType == InvoiceApprovalStepType.Finance && canApproveFinance &&
                  task.RequiredPermission == AppPermissionNames.CanApproveInvoiceApplications)))
            .Select(task => (Guid?)task.InvoiceApplicationId)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
