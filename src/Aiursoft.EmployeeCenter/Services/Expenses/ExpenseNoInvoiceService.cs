using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

// Retained for callers and historical data compatibility; this service never changes records.
public class ExpenseNoInvoiceService : IScopedDependency
{
    public ExpenseNoInvoiceService(EmployeeCenterDbContext dbContext, AuditService auditService, OutboxService outboxService) { }

    public Task<ExpenseNoInvoiceException> RequestAsync(Guid claimId, long expenseItemId, NoInvoiceReasonCode reasonCode, string explanation, User actor, CancellationToken cancellationToken = default) =>
        Task.FromException<ExpenseNoInvoiceException>(new InvalidOperationException(ExpenseInvoiceCompliance.DisabledMessage));

    public Task ReviewAsync(Guid claimId, long id, long expectedVersion, NoInvoiceExceptionStatus action, string comment, User actor, bool canApproveFinance, CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException(ExpenseInvoiceCompliance.DisabledMessage));
}
