using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class DocumentExtraction
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid InvoiceDocumentId { get; set; }
    [ForeignKey(nameof(InvoiceDocumentId))] public InvoiceDocument? InvoiceDocument { get; set; }
    public int Revision { get; set; }
    [Required] public required string RawResponseJson { get; init; }
    public string? PlainText { get; init; }
    public string? CandidateJson { get; init; }
    [MaxLength(100)] public string? ProcessorVersion { get; init; }
    public decimal? AverageConfidence { get; init; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public ICollection<InvoiceExtractionCandidate> Candidates { get; init; } = new List<InvoiceExtractionCandidate>();
}
