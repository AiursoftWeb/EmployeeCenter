using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum ProcurementDutyStage { Draft, Procurement, Finance, AccountsPayable, Returned }

public class PurchaseContract : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    [Required, MaxLength(50)] public required string ContractNo { get; init; }
    [MaxLength(100)] public string? ExternalContractNo { get; set; }
    [Required, MaxLength(200)] public required string Name { get; set; }
    public int ProjectId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(ProjectId))] public Project? Project { get; set; }
    public int BuyerCompanyEntityId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(BuyerCompanyEntityId))] public CompanyEntity? BuyerCompanyEntity { get; set; }
    public int SupplierId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(SupplierId))] public Supplier? Supplier { get; set; }
    public int? ArchiveContractId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(ArchiveContractId))] public Contract? ArchiveContract { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public decimal ContractAmount { get; set; }
    [MaxLength(1000)] public string? PaymentTerms { get; set; }
    public ContractPaymentTiming PaymentTiming { get; set; } = ContractPaymentTiming.Unspecified;
    [MaxLength(8000)] public string? PaymentPlanJson { get; set; }
    public bool UsesDutyWorkflow { get; set; }
    public ProcurementDutyStage DutyStage { get; set; }
    [MaxLength(255)] public string? ProcurementReviewedById { get; set; }
    [MaxLength(255)] public string? FinanceReviewedById { get; set; }
    [MaxLength(255)] public string? AccountsPayableOwnerId { get; set; }
    public bool RequiresOwnerConfirmation { get; set; }
    [MaxLength(255)] public string? ConfirmationAssigneeId { get; set; }
    public DateTime? ConfirmationSubmittedAt { get; set; }
    public DateTime? OwnerConfirmedAt { get; set; }
    [MaxLength(255)] public string? OwnerConfirmedById { get; set; }
    [MaxLength(1000)] public string? ConfirmationReturnReason { get; set; }
    public DateTime SignedAt { get; set; }
    public DateTime? EffectiveUntil { get; set; }
    public PurchaseContractStatus Status { get; set; } = PurchaseContractStatus.Draft;
    [MaxLength(255)] public string? CreatedById { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(CreatedById))] public User? CreatedBy { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
    public long FinancialVersion { get; set; }
    [InverseProperty(nameof(PurchaseOrder.PurchaseContract))]
    public ICollection<PurchaseOrder> PurchaseOrders { get; init; } = new List<PurchaseOrder>();
}
