using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class Payment : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    [Required, MaxLength(30)] public required string PaymentNo { get; set; }
    public int CompanyEntityId { get; set; }
    [ForeignKey(nameof(CompanyEntityId))] public CompanyEntity? CompanyEntity { get; set; }
    public Guid? ExpenseClaimId { get; set; }
    [ForeignKey(nameof(ExpenseClaimId))] public ExpenseClaim? ExpenseClaim { get; set; }
    public int? SupplierId { get; set; }
    [ForeignKey(nameof(SupplierId))] public Supplier? Supplier { get; set; }
    public PaymentPurpose Purpose { get; set; } = PaymentPurpose.DirectProject;
    [MaxLength(255)] public string? PayeeUserId { get; set; }
    [ForeignKey(nameof(PayeeUserId))] public User? PayeeUser { get; set; }
    [MaxLength(100)] public string? PayeeDisplayName { get; set; }
    [MaxLength(200)] public string? RecipientBankNameSnapshot { get; set; }
    [MaxLength(100)] public string? RecipientAccountNameSnapshot { get; set; }
    [MaxLength(100)] public string? RecipientBankAccountSnapshot { get; set; }
    [MaxLength(12)] public string? RecipientAccountLast4 { get; set; }
    [MaxLength(100)] public string? BankTransferReference { get; set; }
    [MaxLength(500)] public string? PaymentVoucherPath { get; set; }
    public PaymentEvidenceStatus EvidenceStatus { get; set; } = PaymentEvidenceStatus.NotRequired;
    [MaxLength(255)] public string? EvidenceSubmittedById { get; set; }
    [ForeignKey(nameof(EvidenceSubmittedById))] public User? EvidenceSubmittedBy { get; set; }
    public DateTime? EvidenceSubmittedAt { get; set; }
    [MaxLength(500)] public string? ExecutionException { get; set; }
    [MaxLength(255)] public string? ExecutionExceptionResolvedById { get; set; }
    public DateTime? ExecutionExceptionResolvedAt { get; set; }
    public decimal Amount { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    [MaxLength(500)] public string? Description { get; set; }
    public PaymentBusinessStatus BusinessStatus { get; set; } = PaymentBusinessStatus.Draft;
    public PaymentApprovalStatus ApprovalStatus { get; set; } = PaymentApprovalStatus.NotStarted;
    public PaymentExecutionStatus ExecutionStatus { get; set; } = PaymentExecutionStatus.NotStarted;
    public int? LedgerTransactionId { get; set; }
    [ForeignKey(nameof(LedgerTransactionId))] public Transaction? LedgerTransaction { get; set; }
    [MaxLength(255)] public string? RequestedById { get; set; }
    [ForeignKey(nameof(RequestedById))] public User? RequestedBy { get; set; }
    [MaxLength(255)] public string? ExecutedById { get; set; }
    [ForeignKey(nameof(ExecutedById))] public User? ExecutedBy { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public long Version { get; set; }
    public long SettlementVersion { get; set; }
    public ICollection<PaymentAllocation> Allocations { get; init; } = new List<PaymentAllocation>();
    public ICollection<PaymentApprovalTask> ApprovalTasks { get; init; } = new List<PaymentApprovalTask>();
    public ICollection<PaymentSettlement> Settlements { get; init; } = new List<PaymentSettlement>();
}
