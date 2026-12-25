using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class Receipt : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required, MaxLength(30)]
    public required string ReceiptNo { get; set; }

    public int CompanyEntityId { get; set; }
    [ForeignKey(nameof(CompanyEntityId))]
    public CompanyEntity? CompanyEntity { get; set; }

    public int? CustomerId { get; set; }
    [ForeignKey(nameof(CustomerId))]
    public Customer? Customer { get; set; }

    public int FinanceAccountId { get; set; }
    [ForeignKey(nameof(FinanceAccountId))]
    public FinanceAccount? FinanceAccount { get; set; }

    public decimal Amount { get; set; }

    [Required, MaxLength(10)]
    public required string Currency { get; set; }

    public DateTime ReceivedAt { get; set; }

    [MaxLength(200)]
    public string? BankReference { get; set; }

    [MaxLength(500)]
    public string? Description { get; set; }

    public ReceiptStatus Status { get; set; } = ReceiptStatus.Draft;

    public int? LedgerTransactionId { get; set; }
    [ForeignKey(nameof(LedgerTransactionId))]
    public Transaction? LedgerTransaction { get; set; }

    [MaxLength(255)] public string? CreatedById { get; set; }
    [ForeignKey(nameof(CreatedById))] public User? CreatedBy { get; set; }
    [MaxLength(255)] public string? ConfirmedById { get; set; }
    [ForeignKey(nameof(ConfirmedById))] public User? ConfirmedBy { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public DateTime? ConfirmedAt { get; set; }
    [MaxLength(100)] public string? LegacySource { get; set; }
    [MaxLength(100)] public string? LegacyId { get; set; }
    [MaxLength(4000)] public string? LegacyMigrationMetadataJson { get; set; }
    public long Version { get; set; }
    public long AllocationVersion { get; set; }

    public ICollection<ReceiptAllocation> Allocations { get; init; } = new List<ReceiptAllocation>();
}
