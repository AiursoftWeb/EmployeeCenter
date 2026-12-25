using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.ProjectManagement;

public enum ProjectNodeEditPolicy
{
    FullEdit,
    ReferencedDraft,
    OperationalOnly,
    ReadOnly
}

public sealed record ProjectNodePolicyResult(
    int ProjectId,
    int NodeId,
    ProjectNodeEditPolicy EditPolicy,
    bool HasInvoicePlanReferences,
    bool HasNonDraftContract,
    bool HasInvoiceApplications,
    string Explanation)
{
    public bool CanEdit => EditPolicy != ProjectNodeEditPolicy.ReadOnly;
    public bool CanEditStructure => EditPolicy is ProjectNodeEditPolicy.FullEdit or ProjectNodeEditPolicy.ReferencedDraft;
    public bool CanDelete => EditPolicy == ProjectNodeEditPolicy.FullEdit;
    public bool IsReadOnly => EditPolicy == ProjectNodeEditPolicy.ReadOnly;
}

public class ProjectNodePolicyService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public async Task<ProjectNodePolicyResult> GetAsync(
        int projectId,
        int nodeId,
        CancellationToken cancellationToken = default)
    {
        var node = await dbContext.ProjectNodes.AsNoTracking()
            .Where(item => item.Id == nodeId && item.ProjectId == projectId)
            .Select(item => new { item.Id, item.Status, ProjectStatus = item.Project!.Status })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Project node not found.");

        var references = await ReferenceStatesAsync(projectId, [nodeId], cancellationToken);
        return Classify(projectId, node.Id, node.Status, node.ProjectStatus,
            references.GetValueOrDefault(node.Id));
    }

    public async Task<IReadOnlyDictionary<int, ProjectNodePolicyResult>> GetForProjectAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        var project = await dbContext.Projects.AsNoTracking()
            .Where(item => item.Id == projectId)
            .Select(item => new
            {
                item.Status,
                Nodes = item.Nodes.Select(node => new { node.Id, node.Status }).ToList()
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");
        var nodeIds = project.Nodes.Select(node => node.Id).ToArray();
        var references = await ReferenceStatesAsync(projectId, nodeIds, cancellationToken);
        return project.Nodes.ToDictionary(
            node => node.Id,
            node => Classify(projectId, node.Id, node.Status, project.Status,
                references.GetValueOrDefault(node.Id)));
    }

    public async Task<Project> LockProjectAsync(int projectId, CancellationToken cancellationToken = default)
    {
        if (!dbContext.Database.IsRelational())
        {
            return await dbContext.Projects.SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken)
                ?? throw new KeyNotFoundException("Project not found.");
        }
        if (dbContext.Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("A transaction is required before locking a project node aggregate.");
        }

        if (dbContext.Database.IsSqlite())
        {
            var affected = await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Projects SET Id = Id WHERE Id = {projectId}", cancellationToken);
            if (affected != 1) throw new KeyNotFoundException("Project not found.");
        }

        if (IsMySql())
        {
            return await dbContext.Projects
                .FromSqlInterpolated($"SELECT * FROM Projects WHERE Id = {projectId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new KeyNotFoundException("Project not found.");
        }

        return await dbContext.Projects.SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");
    }

    public async Task LockBillingReferencesAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        if (!IsMySql()) return;
        if (dbContext.Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("A transaction is required before locking billing references.");
        }

        // Aggregate lock order is always Project, then SalesContract Id, then InvoicePlan Id.
        await dbContext.SalesContracts
            .FromSqlInterpolated($"SELECT * FROM SalesContracts WHERE ProjectId = {projectId} ORDER BY Id FOR UPDATE")
            .ToListAsync(cancellationToken);
        await dbContext.InvoicePlans
            .FromSqlInterpolated($"SELECT ip.* FROM InvoicePlans ip INNER JOIN SalesContracts sc ON sc.Id = ip.SalesContractId WHERE sc.ProjectId = {projectId} ORDER BY ip.SalesContractId, ip.Id FOR UPDATE")
            .ToListAsync(cancellationToken);
    }

    public async Task<ProjectNodePolicyResult> GetForMutationAsync(
        Project project,
        ProjectNode node,
        CancellationToken cancellationToken = default)
    {
        if (project.Id != node.ProjectId)
        {
            throw new KeyNotFoundException("Project node not found.");
        }
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("A transaction is required before evaluating a mutable project node.");
        }

        await LockBillingReferencesAsync(project.Id, cancellationToken);
        var references = await ReferenceStatesAsync(project.Id, [node.Id], cancellationToken);
        return Classify(project.Id, node.Id, node.Status, project.Status,
            references.GetValueOrDefault(node.Id));
    }

    private async Task<Dictionary<int, ReferenceState>> ReferenceStatesAsync(
        int projectId,
        IReadOnlyCollection<int> nodeIds,
        CancellationToken cancellationToken)
    {
        if (nodeIds.Count == 0) return [];
        var rows = await dbContext.InvoicePlans
            .Where(plan => plan.ProjectNodeId.HasValue &&
                           nodeIds.Contains(plan.ProjectNodeId.Value) &&
                           plan.ProjectNode!.ProjectId == projectId)
            .OrderBy(plan => plan.SalesContractId)
            .ThenBy(plan => plan.Id)
            .Select(plan => new
            {
                NodeId = plan.ProjectNodeId!.Value,
                ContractStatus = plan.SalesContract!.Status,
                HasApplications = plan.InvoiceApplications.Any()
            })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(row => row.NodeId).ToDictionary(
            group => group.Key,
            group => new ReferenceState(
                true,
                group.Any(row => row.ContractStatus != SalesContractStatus.Draft),
                group.Any(row => row.HasApplications)));
    }

    private static ProjectNodePolicyResult Classify(
        int projectId,
        int nodeId,
        ProjectNodeStatus nodeStatus,
        ProjectStatus projectStatus,
        ReferenceState? references)
    {
        var state = references ?? new ReferenceState(false, false, false);
        if (nodeStatus == ProjectNodeStatus.Completed ||
            projectStatus is ProjectStatus.Closed or ProjectStatus.Cancelled)
        {
            var explanation = nodeStatus == ProjectNodeStatus.Completed
                ? "Completed nodes are historical and read-only."
                : "Nodes on closed or cancelled projects are read-only.";
            return new(projectId, nodeId, ProjectNodeEditPolicy.ReadOnly,
                state.HasReferences, state.HasNonDraftContract, state.HasApplications, explanation);
        }
        if (!state.HasReferences)
        {
            return new(projectId, nodeId, ProjectNodeEditPolicy.FullEdit,
                false, false, false, "No invoice plan references this node.");
        }
        if (state.HasNonDraftContract || state.HasApplications)
        {
            return new(projectId, nodeId, ProjectNodeEditPolicy.OperationalOnly,
                true, state.HasNonDraftContract, state.HasApplications,
                "Structure locked by active contract or invoice activity");
        }
        return new(projectId, nodeId, ProjectNodeEditPolicy.ReferencedDraft,
            true, false, false, "Referenced by draft invoice plan");
    }

    private bool IsMySql() =>
        dbContext.Database.ProviderName?.Contains("MySql", StringComparison.OrdinalIgnoreCase) == true;

    private sealed record ReferenceState(bool HasReferences, bool HasNonDraftContract, bool HasApplications);
}
