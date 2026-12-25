namespace Aiursoft.EmployeeCenter.Services.Procurement;

public sealed class SupplierCodeConflictException(Exception? innerException = null)
    : InvalidOperationException("A supplier with this code already exists. Use the existing supplier or enter a different code.", innerException)
{
}
