using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class IntangibleAssetDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Supplier { get; set; }
    public string? Account { get; set; }
    public bool HasPassword { get; set; }
    public string? Password { get; set; }
    public string? ManagementUrl { get; set; }
    public string? FilingNumber { get; set; }
    public string? FilingSubject { get; set; }
    public string? FilingQueryMethod { get; set; }
    public DateTime? RegistrationDate { get; set; }
    public DateTime? ExpirationDate { get; set; }
    public decimal? PurchasePrice { get; set; }
    public string Currency { get; set; } = "CNY";
    public string? TrademarkImageUrl { get; set; }
    public string? TrademarkImageDownloadUrl { get; set; }
    public string? InvoiceFileUrl { get; set; }
    public string? InvoiceDownloadUrl { get; set; }
    public string? RegistrationCertificateUrl { get; set; }
    public string? RegistrationCertificateDownloadUrl { get; set; }
    public bool IsPublic { get; set; }
    public int? CompanyEntityId { get; set; }
    public string? CompanyEntityName { get; set; }
    public string? AssigneeId { get; set; }
    public string? AssigneeDisplayName { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class IntangibleAssetListResponse : AiurResponse
{
    public List<IntangibleAssetDto> Assets { get; set; } = [];
}

public sealed class MyIntangibleAssetsResponse : AiurResponse
{
    public List<IntangibleAssetDto> PublicAssets { get; set; } = [];
    public List<IntangibleAssetDto> AssignedToMe { get; set; } = [];
}

public sealed class IntangibleAssetDetailResponse : AiurResponse
{
    public IntangibleAssetDto Asset { get; set; } = new();
}

public sealed class CreateIntangibleAssetRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required]
    public string Type { get; set; } = "Domain";

    [Required]
    public string Status { get; set; } = "Active";

    [MaxLength(200)]
    public string? Supplier { get; set; }

    [MaxLength(100)]
    public string? Account { get; set; }

    [MaxLength(100)]
    public string? Password { get; set; }

    [MaxLength(500)]
    public string? ManagementUrl { get; set; }

    [MaxLength(100)]
    public string? FilingNumber { get; set; }

    [MaxLength(200)]
    public string? FilingSubject { get; set; }

    [MaxLength(1000)]
    public string? FilingQueryMethod { get; set; }

    public DateTime? RegistrationDate { get; set; }
    public DateTime? ExpirationDate { get; set; }
    public decimal? PurchasePrice { get; set; }

    [MaxLength(10)]
    public string Currency { get; set; } = "CNY";

    [MaxLength(500)]
    public string? TrademarkImageUrl { get; set; }

    [MaxLength(500)]
    public string? InvoiceFileUrl { get; set; }

    [MaxLength(500)]
    public string? RegistrationCertificateUrl { get; set; }

    public bool IsPublic { get; set; }
    public int? CompanyEntityId { get; set; }

    [MaxLength(255)]
    public string? AssigneeId { get; set; }

    [MaxLength(2000)]
    public string? Description { get; set; }
}

public sealed class UpdateIntangibleAssetRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required]
    public string Type { get; set; } = "Domain";

    [Required]
    public string Status { get; set; } = "Active";

    [MaxLength(200)]
    public string? Supplier { get; set; }

    [MaxLength(100)]
    public string? Account { get; set; }

    [MaxLength(100)]
    public string? Password { get; set; }

    public bool KeepExistingPassword { get; set; }

    [MaxLength(500)]
    public string? ManagementUrl { get; set; }

    [MaxLength(100)]
    public string? FilingNumber { get; set; }

    [MaxLength(200)]
    public string? FilingSubject { get; set; }

    [MaxLength(1000)]
    public string? FilingQueryMethod { get; set; }

    public DateTime? RegistrationDate { get; set; }
    public DateTime? ExpirationDate { get; set; }
    public decimal? PurchasePrice { get; set; }

    [MaxLength(10)]
    public string Currency { get; set; } = "CNY";

    [MaxLength(500)]
    public string? TrademarkImageUrl { get; set; }

    [MaxLength(500)]
    public string? InvoiceFileUrl { get; set; }

    [MaxLength(500)]
    public string? RegistrationCertificateUrl { get; set; }

    public bool IsPublic { get; set; }
    public int? CompanyEntityId { get; set; }

    [MaxLength(255)]
    public string? AssigneeId { get; set; }

    [MaxLength(2000)]
    public string? Description { get; set; }
}

public sealed class AssignIntangibleAssetRequest
{
    [Required]
    [MaxLength(255)]
    public string AssigneeId { get; set; } = string.Empty;
}
