namespace Aiursoft.EmployeeCenter.Entities;

public enum ExpenseInvoiceValidationFailureCode
{
    ExactFileDuplicate = 1,
    InvoiceIdentityDuplicate = 2,
    AttachmentIntegrityFailed = 3,
    BuyerTaxIdentifierMismatch = 4,
    RecognizedTotalMismatch = 5
}
