using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.ProjectManagement;

public class ProjectQueryService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public IQueryable<Project> AccessibleProjects(string userId, bool canViewAll)
    {
        var projects = dbContext.Projects.AsNoTracking();
        if (canViewAll)
        {
            return projects;
        }

        return projects.Where(project =>
            project.CreatedById == userId ||
            project.ManagerId == userId ||
            project.Members.Any(member => member.UserId == userId && member.IsActive));
    }

    public Task<bool> CanAccessAsync(
        int projectId,
        string userId,
        bool canViewAll,
        CancellationToken cancellationToken = default) =>
        AccessibleProjects(userId, canViewAll).AnyAsync(project => project.Id == projectId, cancellationToken);

    public IQueryable<Project> EditableProjects(string userId, bool canAdminister) =>
        dbContext.Projects.AsNoTracking().Where(project =>
            project.Status != ProjectStatus.Closed &&
            project.Status != ProjectStatus.Cancelled &&
            (canAdminister || project.CreatedById == userId || project.ManagerId == userId));

    public Task<bool> CanEditAsync(
        int projectId,
        string userId,
        bool canAdminister,
        CancellationToken cancellationToken = default) =>
        EditableProjects(userId, canAdminister)
            .AnyAsync(project => project.Id == projectId, cancellationToken);

    public async Task<bool> HasDownstreamBusinessDataAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        if (await dbContext.ProjectBudgets.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId, cancellationToken) ||
            await dbContext.ProjectBudgetCommitments.AsNoTracking()
                .AnyAsync(item => item.ProjectBudget!.ProjectId == projectId, cancellationToken) ||
            await dbContext.ProjectCosts.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId || item.CostObject!.ProjectId == projectId, cancellationToken))
        {
            return true;
        }

        if (await dbContext.SalesContracts.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId, cancellationToken) ||
            await dbContext.Receivables.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId, cancellationToken) ||
            await dbContext.SalesInvoices.AsNoTracking()
                .AnyAsync(item => item.SalesContract!.ProjectId == projectId, cancellationToken) ||
            await dbContext.ReceiptAllocations.AsNoTracking()
                .AnyAsync(item => item.Receivable!.ProjectId == projectId, cancellationToken))
        {
            return true;
        }

        if (await dbContext.PurchaseContracts.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId, cancellationToken) ||
            await dbContext.PurchaseOrderAllocations.AsNoTracking()
                .AnyAsync(item => item.CostObject!.ProjectId == projectId, cancellationToken) ||
            await dbContext.PurchaseOrderApprovalTasks.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId, cancellationToken) ||
            await dbContext.DeliveryAcceptances.AsNoTracking()
                .AnyAsync(item => item.PurchaseOrder!.Lines.Any(line => line.Allocations
                    .Any(allocation => allocation.CostObject!.ProjectId == projectId)), cancellationToken))
        {
            return true;
        }

        if (await dbContext.ExpenseItems.AsNoTracking()
                .AnyAsync(item => item.CostObject!.ProjectId == projectId, cancellationToken) ||
            await dbContext.ExpenseCostAllocations.AsNoTracking()
                .AnyAsync(item => item.CostObject!.ProjectId == projectId, cancellationToken) ||
            await dbContext.ExpenseApprovalTasks.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId, cancellationToken) ||
            await dbContext.PaymentAllocations.AsNoTracking()
                .AnyAsync(item => item.CostObject!.ProjectId == projectId, cancellationToken) ||
            await dbContext.PaymentApprovalTasks.AsNoTracking()
                .AnyAsync(item => item.ProjectId == projectId, cancellationToken))
        {
            return true;
        }

        return false;
    }
}
