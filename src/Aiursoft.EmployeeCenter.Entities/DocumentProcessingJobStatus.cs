namespace Aiursoft.EmployeeCenter.Entities;

public enum DocumentProcessingJobStatus
{
    Pending,
    Processing,
    RetryWaiting,
    Succeeded,
    Failed,
    Cancelled
}
