namespace Aiursoft.EmployeeCenter.Entities;

public static class InvoicePlanOrderingExtensions
{
    public static IOrderedQueryable<InvoicePlan> OrderByBusinessDisplay(this IQueryable<InvoicePlan> plans) =>
        plans.OrderBy(plan => plan.ProjectNode == null ? 1 : 0)
            .ThenBy(plan => plan.ProjectNode != null ? plan.ProjectNode.Sequence : int.MaxValue)
            .ThenBy(plan => plan.PlannedInvoiceDate)
            .ThenBy(plan => plan.Sequence)
            .ThenBy(plan => plan.Id);

    public static IOrderedEnumerable<InvoicePlan> OrderByBusinessDisplay(this IEnumerable<InvoicePlan> plans) =>
        plans.OrderBy(plan => plan.ProjectNode == null ? 1 : 0)
            .ThenBy(plan => plan.ProjectNode?.Sequence ?? int.MaxValue)
            .ThenBy(plan => plan.PlannedInvoiceDate)
            .ThenBy(plan => plan.Sequence)
            .ThenBy(plan => plan.Id);
}
