using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace Aiursoft.EmployeeCenter.Entities;

public class CompanyEntity
{
    [Key]
    public int Id { get; init; }

    [MaxLength(200)]
    public required string CompanyName { get; set; }

    [MaxLength(200)]
    public string? CompanyNameEnglish { get; set; }

    /// <summary>
    /// Mainland: Unified Social Credit Code
    /// HK: BR Number
    /// </summary>
    [MaxLength(50)]
    public required string EntityCode { get; set; }

    /// <summary>
    /// HK: CI Number
    /// </summary>
    [MaxLength(50)]
    public string? CINumber { get; set; }

    [MaxLength(500)]
    public string? RegisteredAddress { get; set; }

    [MaxLength(500)]
    public string? OfficeAddress { get; set; }

    [MaxLength(20)]
    public string? ZipCode { get; set; }

    /// <summary>
    /// Mainland: Legal Representative
    /// HK: Director
    /// </summary>
    [MaxLength(100)]
    public string? LegalRepresentative { get; set; }

    [MaxLength(100)]
    public string? LegalRepresentativeLegalName { get; set; }

    [MaxLength(100)]
    public string? CompanyType { get; set; }

    public DateTime? EstablishmentDate { get; set; }

    /// <summary>
    /// Mainland: Business Term
    /// HK: BR Expiry Date
    /// </summary>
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

    // Mainland Specific
    [MaxLength(50)]
    public string? RegisteredCapital { get; set; }

    [MaxLength(50)]
    public string? OperationStatus { get; set; } // Open, Closed

    // HK Specific
    [MaxLength(500)]
    public string? SCRLocation { get; set; }

    [MaxLength(100)]
    public string? CompanySecretary { get; set; }

    [MaxLength(10)]
    public string BaseCurrency { get; set; } = "CNY";

    [MaxLength(50)]
    public string? CustomerCode { get; set; }

    public bool CanOwnProjects { get; set; }

    public bool CanBeCustomer { get; set; }

    public bool IsActive { get; set; } = true;

    public bool CreateLedger { get; set; }

    public static Expression<Func<CompanyEntity, bool>> LedgerEligibility { get; } =
        company => company.CreateLedger || (company.IsActive && company.CanOwnProjects);

    private static readonly Func<CompanyEntity, bool> EvaluateLedgerEligibility = LedgerEligibility.Compile();

    [NotMapped]
    public bool HasLedger => EvaluateLedgerEligibility(this);

    public Customer? Customer { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
}

public static partial class CompanyEntityTaxIdentifierPolicy
{
    public static bool IsVerifiableTaxIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (MainlandUnifiedSocialCreditCode().IsMatch(value) || HongKongBusinessRegistrationNumber().IsMatch(value));

    [GeneratedRegex("^[0-9A-HJ-NPQRTUWXY]{18}$", RegexOptions.CultureInvariant)]
    private static partial Regex MainlandUnifiedSocialCreditCode();

    [GeneratedRegex("^[0-9]{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex HongKongBusinessRegistrationNumber();
}
