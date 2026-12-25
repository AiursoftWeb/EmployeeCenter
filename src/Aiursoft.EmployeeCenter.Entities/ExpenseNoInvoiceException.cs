using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum NoInvoiceReasonCode
{
    MerchantDidNotProvide,
    LostOrDamaged,
    NonInvoiceableFee,
    Emergency,
    Other
}

public enum NoInvoiceExceptionStatus
{
    Pending,
    Approved,
    Rejected,
    Returned
}

public class ExpenseNoInvoiceException : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public long ExpenseItemId { get; set; }
    [ForeignKey(nameof(ExpenseItemId))] public ExpenseItem? ExpenseItem { get; set; }
    public NoInvoiceReasonCode ReasonCode { get; set; }
    [Required, MaxLength(1000)] public required string Explanation { get; set; }
    [Required, MaxLength(255)] public required string RequestedById { get; set; }
    [ForeignKey(nameof(RequestedById))] public User? RequestedBy { get; set; }
    [MaxLength(100)] public required string RequestedByDisplayName { get; set; }
    public NoInvoiceExceptionStatus Status { get; set; } = NoInvoiceExceptionStatus.Pending;
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(255)] public string? ReviewedById { get; set; }
    [ForeignKey(nameof(ReviewedById))] public User? ReviewedBy { get; set; }
    [MaxLength(100)] public string? ReviewedByDisplayName { get; set; }
    [MaxLength(1000)] public string? ReviewComment { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public long Version { get; set; }
}
