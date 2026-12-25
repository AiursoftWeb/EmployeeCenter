using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.SupplierPrepaymentViewModels;

public class MilestoneInput
{
    [Required] public Guid ContractId { get; set; }
    [Required] public Guid OrderId { get; set; }
    [Range(typeof(decimal), "0.01", "999999999999999")] public decimal Amount { get; set; }
    [Required, StringLength(200)] public string Trigger { get; set; } = string.Empty;
    public DateTime? DueDate { get; set; }
    public bool RequiresInvoiceBeforePayment { get; set; }
    [Required] public ContractPaymentTiming PaymentTiming { get; set; } = ContractPaymentTiming.Unspecified;
    public bool InvoiceRequirementConfirmed { get; set; }
}

public class MilestoneDueDateCorrectionInput
{
    [Required] public Guid MilestoneId { get; set; }
    public long ExpectedVersion { get; set; }
    public DateTime? DueDate { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
}

public class ExecuteInput
{
    [Range(1, int.MaxValue)] public int SourceAccountId { get; set; }
    [Range(1, int.MaxValue)] public int AdvanceAccountId { get; set; }
    [StringLength(100)] public string? BankReference { get; set; }
    [Required, StringLength(500)] public string VoucherPath { get; set; } = string.Empty;
    [Range(typeof(bool), "true", "true", ErrorMessage = "Confirm the recipient details against the actual bank transfer before posting.")]
    public bool RecipientVerified { get; set; }
}

public class OffsetInput
{
    [Required] public Guid PayableId { get; set; }
    [Range(typeof(decimal), "0.01", "999999999999999")] public decimal Amount { get; set; }
}

public class ConfirmOffsetInput
{
    [Range(1, int.MaxValue)] public int AdvanceAccountId { get; set; }
    [Range(1, int.MaxValue)] public int PayableAccountId { get; set; }
}

public class SupplierPrepaymentIndexViewModel : UiStackLayoutViewModel
{
    public HashSet<Guid> ActionableApprovalIds { get; set; } = [];
    public HashSet<Guid> ActionableMilestoneIds { get; set; } = [];
    public List<PurchaseContractPaymentMilestone> Milestones { get; set; } = [];
    public List<SupplierPrepayment> Requests { get; set; } = [];
    public List<PurchaseContract> Contracts { get; set; } = [];
    public List<PurchaseOrder> Orders { get; set; } = [];
    public bool CanManage { get; set; }
    public bool CanRequest { get; set; }
}

public class SupplierPrepaymentDetailsViewModel : UiStackLayoutViewModel
{
    public string? ReturnReason { get; set; }
    public bool CanResubmit { get; set; }
    public string? DutyAssignmentStatus { get; set; }
    public bool CanClaimFinance { get; set; }
    public bool CanClaimCashier { get; set; }
    public Dictionary<string, string> People { get; set; } = [];
    public string Person(string? id) => id != null && People.TryGetValue(id, out var name) ? name : "—";
    public required SupplierPrepayment Request { get; set; }
    public List<SupplierPrepaymentApprovalTask> Tasks { get; set; } = [];
    public List<SupplierAdvanceOffset> Offsets { get; set; } = [];
    public List<Payable> Payables { get; set; } = [];
    public List<FinanceAccount> SourceAccounts { get; set; } = [];
    public List<FinanceAccount> AdvanceAccounts { get; set; } = [];
    public List<FinanceAccount> PayableAccounts { get; set; } = [];
    public bool CanApproveProject { get; set; }
    public bool CanApproveFinance { get; set; }
    public bool CanConfirmOffsets { get; set; }
    public bool CanExecute { get; set; }
    public string? VoucherUploadUrl { get; set; }
    public bool CanRequest { get; set; }
}
