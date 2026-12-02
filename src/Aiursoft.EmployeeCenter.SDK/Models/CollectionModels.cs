using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class CollectionRecordDto
{
    public int Id { get; set; }
    public int ChannelId { get; set; }
    public decimal ExpectedAmount { get; set; }
    public decimal ActualAmount { get; set; }
    public DateTime DueDate { get; set; }
    public DateTime? PaidDate { get; set; }
    public string? ReceiptPath { get; set; }
    public string? ReceiptDownloadUrl { get; set; }
    public string? InvoicePath { get; set; }
    public string? InvoiceDownloadUrl { get; set; }
    public string? SwiftReceiptPath { get; set; }
    public string? SwiftReceiptDownloadUrl { get; set; }
    public string? TransactionId { get; set; }
    public string? Remark { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime CreateTime { get; set; }
}

public sealed class CollectionChannelDto
{
    public int Id { get; set; }
    public int PayerId { get; set; }
    public string? PayerName { get; set; }
    public int PayeeId { get; set; }
    public string? PayeeName { get; set; }
    public int? ContractId { get; set; }
    public string? ContractName { get; set; }
    public decimal ReferenceAmount { get; set; }
    public string Currency { get; set; } = "CNY";
    public string PaymentMethod { get; set; } = string.Empty;
    public DateTime StartBillingDate { get; set; }
    public DateTime FirstPaymentDate { get; set; }
    public bool IsRecurring { get; set; }
    public string RecurringPeriod { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime CreateTime { get; set; }
    public int RecordCount { get; set; }
}

public sealed class CollectionChannelListResponse : AiurResponse
{
    public List<CollectionChannelDto> Channels { get; set; } = [];
}

public sealed class CollectionChannelDetailResponse : AiurResponse
{
    public CollectionChannelDto Channel { get; set; } = new();
    public List<CollectionRecordDto> Records { get; set; } = [];
}

public sealed class CollectionRecordDetailResponse : AiurResponse
{
    public CollectionRecordDto Record { get; set; } = new();
}

public sealed class CreateCollectionChannelRequest
{
    public int PayerId { get; set; }
    public int PayeeId { get; set; }
    public int? ContractId { get; set; }
    public decimal ReferenceAmount { get; set; }

    [Required]
    [MaxLength(10)]
    public string Currency { get; set; } = "CNY";

    [Required]
    [MaxLength(200)]
    public string PaymentMethod { get; set; } = string.Empty;

    public DateTime StartBillingDate { get; set; }
    public DateTime FirstPaymentDate { get; set; }
    public bool IsRecurring { get; set; }

    [MaxLength(32)]
    public string RecurringPeriod { get; set; } = "Month";
}

public sealed class UpdateCollectionChannelRequest
{
    public int? PayerId { get; set; }
    public int? PayeeId { get; set; }
    public int? ContractId { get; set; }
    public bool ClearContract { get; set; }
    public decimal? ReferenceAmount { get; set; }

    [MaxLength(10)]
    public string? Currency { get; set; }

    [MaxLength(200)]
    public string? PaymentMethod { get; set; }

    public DateTime? StartBillingDate { get; set; }
    public DateTime? FirstPaymentDate { get; set; }
    public bool? IsRecurring { get; set; }

    [MaxLength(32)]
    public string? RecurringPeriod { get; set; }

    [MaxLength(32)]
    public string? Status { get; set; }
}

public sealed class CreateCollectionRecordRequest
{
    public decimal ExpectedAmount { get; set; }
    public decimal ActualAmount { get; set; }
    public DateTime DueDate { get; set; }
    public DateTime? PaidDate { get; set; }

    [MaxLength(500)]
    public string? ReceiptPath { get; set; }

    [MaxLength(500)]
    public string? InvoicePath { get; set; }

    [MaxLength(500)]
    public string? SwiftReceiptPath { get; set; }

    [MaxLength(200)]
    public string? TransactionId { get; set; }

    [MaxLength(1000)]
    public string? Remark { get; set; }

    [MaxLength(32)]
    public string Status { get; set; } = "Pending";
}

public sealed class UpdateCollectionRecordRequest
{
    public decimal? ExpectedAmount { get; set; }
    public decimal? ActualAmount { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime? PaidDate { get; set; }
    public bool ClearPaidDate { get; set; }

    [MaxLength(500)]
    public string? ReceiptPath { get; set; }
    public bool ClearReceipt { get; set; }

    [MaxLength(500)]
    public string? InvoicePath { get; set; }
    public bool ClearInvoice { get; set; }

    [MaxLength(500)]
    public string? SwiftReceiptPath { get; set; }
    public bool ClearSwiftReceipt { get; set; }

    [MaxLength(200)]
    public string? TransactionId { get; set; }

    [MaxLength(1000)]
    public string? Remark { get; set; }

    [MaxLength(32)]
    public string? Status { get; set; }
}
