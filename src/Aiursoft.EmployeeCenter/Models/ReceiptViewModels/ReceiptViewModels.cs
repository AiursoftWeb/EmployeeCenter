using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ReceiptViewModels;

public class ReceiptIndexViewModel : UiStackLayoutViewModel
{
    public ReceiptIndexViewModel() => PageTitle = "Customer Receipts";
    public IReadOnlyList<Receipt> Receipts { get; set; } = [];
}

public class ReceiptEditorViewModel : UiStackLayoutViewModel
{
    public ReceiptEditorViewModel() => PageTitle = "Register Customer Receipt";
    [Range(1, int.MaxValue)] public int CompanyEntityId { get; set; }
    public int? CustomerId { get; set; }
    [Range(1, int.MaxValue)] public int FinanceAccountId { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal Amount { get; set; }
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
    [DataType(DataType.Date)] public DateTime ReceivedAt { get; set; } = DateTime.UtcNow.Date;
    [MaxLength(200)] public string? BankReference { get; set; }
    [MaxLength(500)] public string? Description { get; set; }
    public int? LedgerTransactionId { get; set; }
    public IReadOnlyList<CompanyEntity> Companies { get; set; } = [];
    public IReadOnlyList<Customer> Customers { get; set; } = [];
    public IReadOnlyList<FinanceAccount> Accounts { get; set; } = [];
    public IReadOnlyList<Transaction> Transactions { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class ReceiptDetailsViewModel : UiStackLayoutViewModel
{
    public ReceiptDetailsViewModel() => PageTitle = "Receipt Details";
    public required Receipt Receipt { get; set; }
    public IReadOnlyList<Receivable> OpenReceivables { get; set; } = [];
    public IReadOnlyList<FinanceAccount> SourceAccounts { get; set; } = [];
    public decimal AllocatedAmount { get; set; }
    public bool CanConfirm { get; set; }
    public bool CanAllocate { get; set; }
    public bool CanManageLedger { get; set; }
}

public class ReceiptAllocationViewModel
{
    [Required] public Guid ReceivableId { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal Amount { get; set; }
}
