namespace Aiursoft.EmployeeCenter.Entities;

public enum InvoiceDocumentProcessingStatus
{
    Queued,
    Processing,
    NeedsConfirmation,
    Confirmed,
    Failed,
    Unsupported,
    NeedsReview
}
