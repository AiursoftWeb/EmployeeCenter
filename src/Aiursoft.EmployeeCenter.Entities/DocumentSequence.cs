using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class DocumentSequence
{
    [Key]
    public int Id { get; init; }

    [Required]
    [MaxLength(50)]
    public required string DocumentType { get; init; }

    public int Year { get; init; }

    public int CurrentValue { get; set; }

    public long Version { get; set; }
}
