namespace Aiursoft.EmployeeCenter.Entities;

public static class ExpenseItemOwnership
{
    public static int? ResolveOwningCostObjectId(this ExpenseItem item) =>
        item.CostObjectId ?? (item.CostAllocations.Count == 1 ? item.CostAllocations.Single().CostObjectId : null);

    public static CostObject? ResolveOwningCostObject(this ExpenseItem item) =>
        item.CostObjectId.HasValue ? item.CostObject :
        item.CostAllocations.Count == 1 ? item.CostAllocations.Single().CostObject : null;
}
