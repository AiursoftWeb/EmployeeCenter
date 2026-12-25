using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class DocumentSequence : IConcurrencyVersioned
{
    [Key]
    public int Id { get; init; }

    [Required]
    [MaxLength(50)]
    public required string DocumentType { get; set; }

    public int Year { get; set; }

    public int CurrentValue { get; set; }

    public long Version { get; set; }
}
