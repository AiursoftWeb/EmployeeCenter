using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.InvoiceDocumentViewModels;

public class InvoiceDocumentIndexViewModel : UiStackLayoutViewModel
{
    public InvoiceDocumentIndexViewModel() => PageTitle = "Invoice Documents";
    public IReadOnlyList<InvoiceDocument> Documents { get; init; } = [];
}

public class InvoiceDocumentDetailsViewModel : UiStackLayoutViewModel
{
    public InvoiceDocumentDetailsViewModel() => PageTitle = "Invoice Document";
    public long? TargetItemId { get; init; }
    public required InvoiceDocument Document { get; init; }
    public DocumentExtraction? LatestExtraction { get; init; }
    public IReadOnlyList<InvoiceExtractionCandidate> Candidates { get; init; } = [];
    public IReadOnlyList<InvoiceConfirmationRecord> ConfirmationRecords { get; init; } = [];
    public IReadOnlyList<InvoiceDuplicateCandidate> DuplicateCandidates { get; init; } = [];
    public IReadOnlyList<ExpenseItem> ExpenseItems { get; init; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; init; } = [];
    public Aiursoft.EmployeeCenter.Services.Expenses.ExpenseInvoiceCoverage? Coverage { get; init; }
    public IReadOnlyList<string> MatchingWarnings { get; init; } = [];
    public bool IsHistoricalAllocationDocument { get; init; }
    public bool CanEdit { get; init; }
    public bool CanResolveDuplicates { get; init; }
}

public class ConfirmInvoiceDocumentViewModel
{
    public long? TargetItemId { get; set; }
    public Guid Id { get; set; }
    public long Version { get; set; }
    [Required] public InvoiceDocumentType DocumentType { get; set; }
    [MaxLength(50)] public string? InvoiceCode { get; set; }
    [Required, MaxLength(100)] public string InvoiceNumber { get; set; } = string.Empty;
    [MaxLength(200)] public string? SellerName { get; set; }
    [Required, MaxLength(100)] public string SellerTaxIdentifier { get; set; } = string.Empty;
    [MaxLength(100)] public string? BuyerTaxIdentifier { get; set; }
    [Required, DataType(DataType.Date)] public DateTime IssueDate { get; set; } = DateTime.UtcNow.Date;
    [Range(typeof(decimal), "0", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal? NetAmount { get; set; }
    [Range(typeof(decimal), "0", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal? TaxAmount { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal GrossAmount { get; set; }
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
}

public class ResolveInvoiceDuplicateViewModel
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public long Version { get; set; }
    public InvoiceDuplicateDisposition Disposition { get; set; }
    [Required, MaxLength(1000)] public string Comment { get; set; } = string.Empty;
}

public class AllocateInvoiceViewModel
{
    public long? TargetItemId { get; set; }
    public Guid Id { get; set; }
    [Range(1, long.MaxValue)] public long ExpenseItemId { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal Amount { get; set; }
}
