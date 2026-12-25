using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ExpenseCostAllocation : IConcurrencyVersioned
{
    [Key]
    public long Id { get; init; }

    public long ExpenseItemId { get; set; }

    [ForeignKey(nameof(ExpenseItemId))]
    public ExpenseItem? ExpenseItem { get; set; }

    public int CostObjectId { get; set; }

    [ForeignKey(nameof(CostObjectId))]
    public CostObject? CostObject { get; set; }

    public decimal Amount { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public long Version { get; set; }
}
