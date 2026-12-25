using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class Customer : IConcurrencyVersioned
{
    public const string InternalCustomerCode = "INTERNAL-AIURSOFT";
    public const string InternalCustomerName = "苏州艾软科技有限公司（内部）";

    [Key]
    public int Id { get; init; }

    public int? CompanyEntityId { get; set; }

    public CompanyEntity? CompanyEntity { get; set; }

    [Required]
    [MaxLength(50)]
    public required string Code { get; set; }

    [Required]
    [MaxLength(200)]
    public required string LegalName { get; set; }

    [MaxLength(200)]
    public string? ShortName { get; set; }

    [MaxLength(50)]
    public string? TaxIdentifier { get; set; }

    [MaxLength(500)]
    public string? RegisteredAddress { get; set; }

    [MaxLength(10)]
    public string BaseCurrency { get; set; } = "CNY";

    public bool IsInternal { get; set; }

    public bool IsActive { get; set; } = true;

    public long Version { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;

    public ICollection<Project> Projects { get; init; } = new List<Project>();
}
