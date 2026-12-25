using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class InvoiceDuplicateDetectionLock
{
    public const int SingletonId = 1;

    [Key] public int Id { get; init; } = SingletonId;
    public long Revision { get; set; }
}
