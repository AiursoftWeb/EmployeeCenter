using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class AssetCategoryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int ModelCount { get; set; }
}

public sealed class AssetModelDto
{
    public int Id { get; set; }
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string? Specs { get; set; }
}

public sealed class LocationDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class VendorDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ContactInfo { get; set; }
}

public sealed class AssetHistoryDto
{
    public long Id { get; set; }
    public Guid AssetId { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public string? FieldName { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string OperatorId { get; set; } = string.Empty;
    public string? OperatorDisplayName { get; set; }
    public string? Reason { get; set; }
    public DateTime Timestamp { get; set; }
}

public sealed class AssetDto
{
    public Guid Id { get; set; }
    public string AssetTag { get; set; } = string.Empty;
    public string? SerialNumber { get; set; }
    public int ModelId { get; set; }
    public string? ModelName { get; set; }
    public string? Brand { get; set; }
    public string? CategoryName { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? AssigneeId { get; set; }
    public string? AssigneeDisplayName { get; set; }
    public int? LocationId { get; set; }
    public string? LocationName { get; set; }
    public int? CompanyEntityId { get; set; }
    public string? CompanyEntityName { get; set; }
    public DateTime? PurchaseDate { get; set; }
    public decimal? PurchasePrice { get; set; }
    public int? VendorId { get; set; }
    public string? VendorName { get; set; }
    public DateTime? WarrantyExpireDate { get; set; }
    public string? InvoiceFileUrl { get; set; }
    public string? InvoiceDownloadUrl { get; set; }
    public bool? IsReimbursed { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class AssetDetailDto
{
    public AssetDto Asset { get; set; } = new();
    public List<AssetHistoryDto> Histories { get; set; } = [];
}

public sealed class AssetListResponse : AiurResponse
{
    public List<AssetDto> Assets { get; set; } = [];
}

public sealed class AssetDetailResponse : AiurResponse
{
    public AssetDto Asset { get; set; } = new();
    public List<AssetHistoryDto> Histories { get; set; } = [];
}

public sealed class AssetCategoryListResponse : AiurResponse
{
    public List<AssetCategoryDto> Categories { get; set; } = [];
}

public sealed class AssetCategoryResponse : AiurResponse
{
    public AssetCategoryDto Category { get; set; } = new();
}

public sealed class AssetModelListResponse : AiurResponse
{
    public List<AssetModelDto> Models { get; set; } = [];
}

public sealed class AssetModelResponse : AiurResponse
{
    public AssetModelDto Model { get; set; } = new();
}

public sealed class LocationListResponse : AiurResponse
{
    public List<LocationDto> Locations { get; set; } = [];
}

public sealed class LocationResponse : AiurResponse
{
    public LocationDto Location { get; set; } = new();
}

public sealed class VendorListResponse : AiurResponse
{
    public List<VendorDto> Vendors { get; set; } = [];
}

public sealed class VendorResponse : AiurResponse
{
    public VendorDto Vendor { get; set; } = new();
}

public sealed class CreateAssetRequest
{
    [Required]
    [MaxLength(50)]
    public string AssetTag { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? SerialNumber { get; set; }

    [Required]
    public int ModelId { get; set; }

    public string Status { get; set; } = "Idle";

    [MaxLength(255)]
    public string? AssigneeId { get; set; }

    public int? LocationId { get; set; }
    public int? CompanyEntityId { get; set; }
    public DateTime? PurchaseDate { get; set; }
    public decimal? PurchasePrice { get; set; }
    public int? VendorId { get; set; }
    public DateTime? WarrantyExpireDate { get; set; }

    [MaxLength(500)]
    public string? InvoiceFileUrl { get; set; }

    public bool IsReimbursed { get; set; }
}

public sealed class UpdateAssetRequest
{
    [Required]
    [MaxLength(50)]
    public string AssetTag { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? SerialNumber { get; set; }

    [Required]
    public int ModelId { get; set; }

    [Required]
    public string Status { get; set; } = "Idle";

    [MaxLength(255)]
    public string? AssigneeId { get; set; }

    public int? LocationId { get; set; }
    public int? CompanyEntityId { get; set; }
    public DateTime? PurchaseDate { get; set; }
    public decimal? PurchasePrice { get; set; }
    public int? VendorId { get; set; }
    public DateTime? WarrantyExpireDate { get; set; }

    [MaxLength(500)]
    public string? InvoiceFileUrl { get; set; }

    public bool IsReimbursed { get; set; }

    [MaxLength(200)]
    public string? Reason { get; set; }
}

public sealed class AssignAssetRequest
{
    [Required]
    [MaxLength(255)]
    public string AssigneeId { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? Notes { get; set; }
}

public sealed class ReturnAssetRequest
{
    public int? LocationId { get; set; }

    [MaxLength(200)]
    public string? Reason { get; set; }
}

public sealed class RejectAssetRequest
{
    [Required]
    [MaxLength(200)]
    public string Reason { get; set; } = string.Empty;
}

public sealed class CreateAssetCategoryRequest
{
    [Required]
    [MaxLength(50)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(10)]
    public string Code { get; set; } = string.Empty;
}

public sealed class CreateAssetModelRequest
{
    [Required]
    public int CategoryId { get; set; }

    [Required]
    [MaxLength(50)]
    public string Brand { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string ModelName { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string? Specs { get; set; }
}

public sealed class CreateLocationRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;
}

public sealed class CreateVendorRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? ContactInfo { get; set; }
}
