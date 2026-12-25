using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ExpenseItemEvidenceLink : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public long ExpenseItemId { get; set; }
    [ForeignKey(nameof(ExpenseItemId))] public ExpenseItem? ExpenseItem { get; set; }
    public long AttachmentLinkId { get; set; }
    [ForeignKey(nameof(AttachmentLinkId))] public AttachmentLink? AttachmentLink { get; set; }
    [MaxLength(255)] public string? CreatedById { get; set; }
    [ForeignKey(nameof(CreatedById))] public User? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RemovedAt { get; set; }
    public long Version { get; set; }
}
