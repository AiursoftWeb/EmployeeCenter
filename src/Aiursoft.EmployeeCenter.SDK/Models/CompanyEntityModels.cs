using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class CompanyEntityDto
{
    public int Id { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string? CompanyNameEnglish { get; set; }
    public string EntityCode { get; set; } = string.Empty;
    public string? CINumber { get; set; }
    public string? RegisteredAddress { get; set; }
    public string? OfficeAddress { get; set; }
    public string? ZipCode { get; set; }
    public string? LegalRepresentative { get; set; }
    public string? LegalRepresentativeLegalName { get; set; }
    public string? CompanyType { get; set; }
    public DateTime? EstablishmentDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public string? BankName { get; set; }
    public string? BankAccount { get; set; }
    public string? BankAccountName { get; set; }
    public string? SwiftCode { get; set; }
    public string? BankCode { get; set; }
    public string? BankAddress { get; set; }
    public string? LogoPath { get; set; }
    public string? LogoUrl { get; set; }
    public string? SealPath { get; set; }
    public string? SealUrl { get; set; }
    public string? LicensePath { get; set; }
    public string? LicenseUrl { get; set; }
    public string? OrganizationCertificatePath { get; set; }
    public string? OrganizationCertificateUrl { get; set; }
    public string? RegisteredCapital { get; set; }
    public string? OperationStatus { get; set; }
    public string? SCRLocation { get; set; }
    public string? CompanySecretary { get; set; }
    public string? BaseCurrency { get; set; }
    public bool CreateLedger { get; set; }
    public DateTime? LockedBeforeDate { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime UpdateTime { get; set; }
}

public sealed class CompanyEntityLogDto
{
    public int Id { get; set; }
    public int? CompanyEntityId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string? UserDisplayName { get; set; }
    public DateTime LogTime { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Details { get; set; }
}

public sealed class ListCompanyEntitiesResponse : AiurResponse
{
    public List<CompanyEntityDto> Entities { get; set; } = [];
}

public sealed class CompanyEntityResponse : AiurResponse
{
    public CompanyEntityDto Entity { get; set; } = new();
    public int SignedEmployeesCount { get; set; }
    public int IntangibleAssetsCount { get; set; }
    public int? ServersCount { get; set; }
}

public sealed class CompanyEntityLogsResponse : AiurResponse
{
    public List<CompanyEntityLogDto> Logs { get; set; } = [];
}

public sealed class SaveCompanyEntityRequest
{
    [Required]
    [MaxLength(200)]
    public string CompanyName { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? CompanyNameEnglish { get; set; }

    [Required]
    [MaxLength(50)]
    public string EntityCode { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? CINumber { get; set; }

    [MaxLength(500)]
    public string? RegisteredAddress { get; set; }

    [MaxLength(500)]
    public string? OfficeAddress { get; set; }

    [MaxLength(20)]
    public string? ZipCode { get; set; }

    [MaxLength(100)]
    public string? LegalRepresentative { get; set; }

    [MaxLength(100)]
    public string? LegalRepresentativeLegalName { get; set; }

    [MaxLength(100)]
    public string? CompanyType { get; set; }

    public DateTime? EstablishmentDate { get; set; }

    public DateTime? ExpiryDate { get; set; }

    [MaxLength(100)]
    public string? BankName { get; set; }

    [MaxLength(50)]
    public string? BankAccount { get; set; }

    [MaxLength(50)]
    public string? BankAccountName { get; set; }

    [MaxLength(50)]
    public string? SwiftCode { get; set; }

    [MaxLength(50)]
    public string? BankCode { get; set; }

    [MaxLength(500)]
    public string? BankAddress { get; set; }

    [MaxLength(500)]
    public string? LogoPath { get; set; }

    [MaxLength(500)]
    public string? SealPath { get; set; }

    [MaxLength(500)]
    public string? LicensePath { get; set; }

    [MaxLength(500)]
    public string? OrganizationCertificatePath { get; set; }

    [MaxLength(50)]
    public string? RegisteredCapital { get; set; }

    [MaxLength(50)]
    public string? OperationStatus { get; set; }

    [MaxLength(500)]
    public string? SCRLocation { get; set; }

    [MaxLength(100)]
    public string? CompanySecretary { get; set; }

    [MaxLength(10)]
    public string BaseCurrency { get; set; } = "CNY";

    public bool CreateLedger { get; set; }

    public DateTime? LockedBeforeDate { get; set; }
}

public sealed class InvoiceDraftItemDto
{
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal Amount => Quantity * UnitPrice;
}

public sealed class InvoiceDraftResponse : AiurResponse
{
    public int SellerId { get; set; }
    public string SellerName { get; set; } = string.Empty;
    public string? SellerAddress { get; set; }
    public string? SellerEntityCode { get; set; }
    public string? SellerContact { get; set; }
    public int? BuyerId { get; set; }
    public string? BuyerName { get; set; }
    public string? BuyerAddress { get; set; }
    public string? BuyerEntityCode { get; set; }
    public string? BuyerContact { get; set; }
    public string InvoiceNo { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public string Currency { get; set; } = "CNY";
    public string? BankName { get; set; }
    public string? BankAccount { get; set; }
    public string? BankAccountName { get; set; }
    public string? SwiftCode { get; set; }
    public string? BankAddress { get; set; }
    public List<InvoiceDraftItemDto> Items { get; set; } = [];
}
