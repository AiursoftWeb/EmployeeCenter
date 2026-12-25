using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum SupplierPrepaymentStatus { PendingProjectApproval, PendingFinanceApproval, Approved, Paid, Rejected }
public enum SupplierPrepaymentApprovalStep { ProjectManager, Finance }
public enum SupplierAdvanceOffsetStatus { Proposed, Confirmed, Rejected }

public class PurchaseContractPaymentMilestone : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PurchaseContractId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PurchaseContractId))] public PurchaseContract? PurchaseContract { get; set; }
    public Guid PurchaseOrderId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PurchaseOrderId))] public PurchaseOrder? PurchaseOrder { get; set; }
    [Required, MaxLength(200)] public required string Trigger { get; set; }
    public DateTime? DueDate { get; set; }
    public decimal Amount { get; set; }
    public bool RequiresInvoiceBeforePayment { get; set; }
    public bool InvoiceRequirementConfirmed { get; set; }
    public ContractPaymentTiming PaymentTiming { get; set; } = ContractPaymentTiming.Unspecified;
    public long Version { get; set; }
}

public class SupplierPrepayment : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid MilestoneId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(MilestoneId))] public PurchaseContractPaymentMilestone? Milestone { get; set; }
    public int CompanyEntityId { get; set; }
    public int SupplierId { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public decimal Amount { get; set; }
    public decimal OffsetAmount { get; set; }
    public SupplierPrepaymentStatus Status { get; set; } = SupplierPrepaymentStatus.PendingProjectApproval;
    [Required, MaxLength(255)] public required string RequestedById { get; set; }
    [MaxLength(255)] public string? ProjectApprovedById { get; set; }
    [MaxLength(255)] public string? FinanceApprovedById { get; set; }
    [MaxLength(255)] public string? FinanceOwnerId { get; set; }
    [MaxLength(255)] public string? CashierOwnerId { get; set; }
    [MaxLength(255)] public string? ExecutedById { get; set; }
    [MaxLength(200)] public string? RecipientBankNameSnapshot { get; set; }
    [MaxLength(100)] public string? RecipientAccountNameSnapshot { get; set; }
    [MaxLength(100)] public string? RecipientBankAccountSnapshot { get; set; }
    [MaxLength(100)] public string? BankTransferReference { get; set; }
    [MaxLength(500)] public string? PaymentVoucherPath { get; set; }
    public int? AdvanceAccountId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(AdvanceAccountId))] public FinanceAccount? AdvanceAccount { get; set; }
    public int? LedgerTransactionId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(LedgerTransactionId))] public Transaction? LedgerTransaction { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime? PaidAt { get; set; }
    public long Version { get; set; }
}

public class SupplierPrepaymentApprovalTask : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PrepaymentId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PrepaymentId))] public SupplierPrepayment? Prepayment { get; set; }
    public SupplierPrepaymentApprovalStep Step { get; set; }
    [Required, MaxLength(255)] public required string AssigneeId { get; set; }
    [MaxLength(255)] public string? ActedById { get; set; }
    public DateTime? ActedAt { get; set; }
    public bool? Approved { get; set; }
    public long Version { get; set; }
}

public class SupplierAdvanceOffset : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PrepaymentId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PrepaymentId))] public SupplierPrepayment? Prepayment { get; set; }
    public Guid PayableId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PayableId))] public Payable? Payable { get; set; }
    public decimal Amount { get; set; }
    public SupplierAdvanceOffsetStatus Status { get; set; } = SupplierAdvanceOffsetStatus.Proposed;
    [Required, MaxLength(255)] public required string ProposedById { get; set; }
    [MaxLength(255)] public string? ConfirmedById { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime? ConfirmedAt { get; set; }
    public int? LedgerTransactionId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(LedgerTransactionId))] public Transaction? LedgerTransaction { get; set; }
    public long Version { get; set; }
}
