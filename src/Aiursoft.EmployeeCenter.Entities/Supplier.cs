using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class Supplier : IConcurrencyVersioned
{
    [Key] public int Id { get; init; }
    [Required, MaxLength(30)] public required string Code { get; set; }
    [Required, MaxLength(200)] public required string LegalName { get; set; }
    [MaxLength(100)] public string? ShortName { get; set; }
    [MaxLength(100)] public string? TaxIdentifier { get; set; }
    [MaxLength(100)] public string? ContactName { get; set; }
    [MaxLength(100)] public string? ContactInfo { get; set; }
    [MaxLength(200)] public string? BankName { get; set; }
    [MaxLength(100)] public string? BankAccount { get; set; }
    [MaxLength(100)] public string? BankAccountName { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
}
