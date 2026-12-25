using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Payments;
using System.Security.Cryptography;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public class SupplierPrepaymentService(EmployeeCenterDbContext db, CurrencyService currencies, StorageService storage,
    AuditService audit, OutboxService outbox) : IScopedDependency
{
    public IQueryable<SupplierPrepayment> FinanceQueue(string userId)
    {
        var reviewers = PurchaseContractAccess.WithExplicitDuty(db, AppPermissionNames.CanApprovePayments, DateTimeOffset.UtcNow);
        return db.SupplierPrepayments.Where(p => p.Milestone!.PurchaseContract!.UsesDutyWorkflow &&
            p.Status == SupplierPrepaymentStatus.PendingFinanceApproval && (p.FinanceOwnerId == null || p.FinanceOwnerId == userId) &&
            p.RequestedById != userId && p.ProjectApprovedById != userId && reviewers.Any(u => u.Id == userId));
    }

    public async Task ClaimFinanceAsync(Guid id, long version, User actor, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await FinanceQueue(actor.Id).Where(p => p.Id == id && p.Version == version && p.FinanceOwnerId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.FinanceOwnerId, actor.Id).SetProperty(p => p.Version, version + 1), ct) != 1)
            throw new DbUpdateConcurrencyException("The finance duty is unavailable or already claimed.");
        audit.Append("SupplierPrepayment", id.ToString(), "FinanceDutyClaimed", actor);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public IQueryable<SupplierPrepayment> CashierQueue(string userId)
    {
        var cashiers = PurchaseContractAccess.WithExplicitDuty(db, AppPermissionNames.CanExecutePayments, DateTimeOffset.UtcNow);
        return db.SupplierPrepayments.Where(p =>
        p.Milestone!.PurchaseContract!.UsesDutyWorkflow && p.Status == SupplierPrepaymentStatus.Approved &&
        (p.CashierOwnerId == null || p.CashierOwnerId == userId) && p.RequestedById != userId &&
        p.ProjectApprovedById != userId && p.FinanceApprovedById != userId &&
        p.Milestone.PurchaseContract.CreatedById != userId &&
        p.Milestone.PurchaseContract.ProcurementReviewedById != userId &&
        p.Milestone.PurchaseContract.FinanceReviewedById != userId &&
        cashiers.Any(u => u.Id == userId));
    }

    public async Task ClaimCashierAsync(Guid id, long version, User actor, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await CashierQueue(actor.Id).Where(p => p.Id == id && p.Version == version && p.CashierOwnerId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.CashierOwnerId, actor.Id).SetProperty(p => p.Version, version + 1), ct) != 1)
            throw new DbUpdateConcurrencyException("The cashier duty is unavailable or already claimed.");
        audit.Append("SupplierPrepayment", id.ToString(), "CashierDutyClaimed", actor);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task ReturnRequestAsync(Guid id, long version, string reason, User actor, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var request = await db.SupplierPrepayments.Include(p => p.Milestone).ThenInclude(m => m!.PurchaseContract)
            .SingleAsync(p => p.Id == id, ct);
        if (!request.Milestone!.PurchaseContract!.UsesDutyWorkflow || request.Version != version)
            throw new DbUpdateConcurrencyException("The request is not eligible for this workflow.");
        var allowed = request.Status switch
        {
            SupplierPrepaymentStatus.PendingProjectApproval =>
                await SupplierPrepaymentProjectApproval.Actionable(db, actor.Id).AnyAsync(p => p.Id == id, ct),
            SupplierPrepaymentStatus.PendingFinanceApproval => request.FinanceOwnerId == actor.Id &&
                await FinanceQueue(actor.Id).AnyAsync(p => p.Id == id, ct),
            SupplierPrepaymentStatus.Approved => request.CashierOwnerId == actor.Id &&
                await CashierQueue(actor.Id).AnyAsync(p => p.Id == id, ct),
            _ => false
        };
        if (!allowed) throw new UnauthorizedAccessException("Only the current independent owner can return this request.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new InvalidOperationException("Record the return reason.");
        audit.Append("SupplierPrepayment", id.ToString(), "ReturnedToAccountsPayable", actor,
            before: new { request.Status, request.ProjectApprovedById, request.FinanceApprovedById },
            after: new { Reason = reason.Trim(), RecipientId = request.RequestedById });
        request.Status = SupplierPrepaymentStatus.Rejected;
        request.FinanceOwnerId = null;
        request.CashierOwnerId = null;
        request.Version++;
        outbox.Enqueue("SupplierPrepaymentReturned", new { id, request.RequestedById, Reason = reason.Trim() });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task ResubmitRequestAsync(Guid id, long version, string reason, User actor, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var request = await db.SupplierPrepayments.Include(p => p.Milestone).ThenInclude(m => m!.PurchaseContract)
            .SingleAsync(p => p.Id == id, ct);
        if (!request.Milestone!.PurchaseContract!.UsesDutyWorkflow || request.Status != SupplierPrepaymentStatus.Rejected || request.Version != version)
            throw new DbUpdateConcurrencyException("Only the unchanged returned request can be resubmitted.");
        if (request.RequestedById != actor.Id || request.Milestone.PurchaseContract.AccountsPayableOwnerId != actor.Id ||
            !await PurchaseContractAccess.WithExplicitDuty(db, AppPermissionNames.CanCreatePayments, DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id, ct) ||
            !await PurchaseContractAccess.WithExplicitDuty(db, AppPermissionNames.CanViewPayables, DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id, ct))
            throw new UnauthorizedAccessException("Only the assigned AP requestor can resubmit.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000) throw new InvalidOperationException("Record the correction reason.");
        var (contract, order) = await RequireEligibleOrderAsync(request.Milestone.PurchaseContractId, request.Milestone.PurchaseOrderId, ct);
        await RequireInvoiceCoverageAsync(request.Milestone, order, ct);
        var supplier = await db.Suppliers.SingleAsync(x => x.Id == contract.SupplierId, ct);
        if (!supplier.IsActive || string.IsNullOrWhiteSpace(supplier.BankName) || string.IsNullOrWhiteSpace(supplier.BankAccountName) || string.IsNullOrWhiteSpace(supplier.BankAccount))
            throw new InvalidOperationException("Supplier must be active with complete bank details.");
        var manager = await db.Projects.Where(p => p.Id == contract.ProjectId).Select(p => p.ManagerId).SingleAsync(ct);
        if (string.IsNullOrWhiteSpace(manager) || manager == actor.Id) throw new InvalidOperationException("An independent project manager is required.");
        var tasks = await db.SupplierPrepaymentApprovalTasks.Where(t => t.PrepaymentId == id).ToListAsync(ct);
        audit.Append("SupplierPrepayment", id.ToString(), "ResubmittedByAccountsPayable", actor,
            before: new { request.ProjectApprovedById, request.FinanceApprovedById, request.RecipientBankNameSnapshot, request.RecipientAccountNameSnapshot, request.RecipientBankAccountSnapshot,
                Approvals = tasks.Select(t => new { t.Step, t.AssigneeId, t.ActedById, t.Approved, t.ActedAt }).ToArray() },
            after: new { Reason = reason.Trim(), ManagerId = manager });
        foreach (var task in tasks)
        {
            task.AssigneeId = task.Step == SupplierPrepaymentApprovalStep.ProjectManager ? manager : string.Empty;
            task.ActedById = null; task.ActedAt = null; task.Approved = null; task.Version++;
        }
        request.RecipientBankNameSnapshot = supplier.BankName.Trim();
        request.RecipientAccountNameSnapshot = supplier.BankAccountName.Trim();
        request.RecipientBankAccountSnapshot = supplier.BankAccount.Trim();
        request.ProjectApprovedById = null; request.FinanceApprovedById = null;
        request.FinanceOwnerId = null; request.CashierOwnerId = null;
        request.Status = SupplierPrepaymentStatus.PendingProjectApproval;
        request.Version++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<PurchaseContractPaymentMilestone> CorrectMilestoneDueDateAsync(Guid milestoneId,
        long expectedVersion, DateTime? dueDate, string reason, User actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new InvalidOperationException("A correction reason of at most 1000 characters is required.");
        if (dueDate is { } date && date == default)
            throw new InvalidOperationException("The planned payment date must be valid when provided.");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var milestone = await db.PurchaseContractPaymentMilestones
            .SingleOrDefaultAsync(item => item.Id == milestoneId, cancellationToken)
            ?? throw new KeyNotFoundException("Payment milestone not found.");
        if (milestone.Version != expectedVersion)
            throw new DbUpdateConcurrencyException("Payment milestone changed concurrently.");
        await RequireMilestoneOrderAsync(milestone.PurchaseContractId, milestone.PurchaseOrderId, cancellationToken);
        if (await db.SupplierPrepayments.AnyAsync(item => item.MilestoneId == milestoneId, cancellationToken))
            throw new InvalidOperationException("A prepayment request already exists for this milestone.");
        if (milestone.DueDate == dueDate)
            throw new InvalidOperationException("The adjusted planned payment date must differ from the current value.");

        var oldDueDate = milestone.DueDate;
        var correctedAt = DateTime.UtcNow;
        var changed = await db.PurchaseContractPaymentMilestones
            .Where(item => item.Id == milestoneId && item.Version == expectedVersion &&
                !db.SupplierPrepayments.Any(request => request.MilestoneId == item.Id))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.DueDate, dueDate)
                .SetProperty(item => item.Version, item => item.Version + 1), cancellationToken);
        if (changed != 1)
            throw new DbUpdateConcurrencyException("Payment milestone changed or a prepayment request was created concurrently.");
        db.Entry(milestone).State = EntityState.Detached;
        milestone.DueDate = dueDate;
        milestone.Version = expectedVersion + 1;
        audit.Append("PurchaseContractPaymentMilestone", milestoneId.ToString(), "DueDateCorrected", actor,
            before: new { DueDate = oldDueDate }, after: new { DueDate = dueDate },
            metadata: new { Reason = reason.Trim(), CorrectedAtUtc = correctedAt, milestone.PurchaseContractId, milestone.PurchaseOrderId });
        outbox.Enqueue("PurchaseContractPaymentMilestoneDueDateCorrected", new
        {
            MilestoneId = milestoneId, milestone.PurchaseContractId, milestone.PurchaseOrderId,
            OldDueDate = oldDueDate, NewDueDate = dueDate, ActorId = actor.Id,
            Reason = reason.Trim(), CorrectedAtUtc = correctedAt
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return milestone;
    }

    public async Task<PurchaseContractPaymentMilestone> CreateMilestoneAsync(Guid contractId, Guid orderId,
        decimal amount, string trigger, DateTime? dueDate, bool requiresInvoiceBeforePayment, User actor,
        CancellationToken cancellationToken = default, ContractPaymentTiming paymentTiming = ContractPaymentTiming.Unspecified,
        bool invoiceRequirementConfirmed = false)
    {
        var (contract, order) = await RequireMilestoneOrderAsync(contractId, orderId, cancellationToken);
        if (contract.RequiresOwnerConfirmation)
            throw new InvalidOperationException("Owner-confirmed contract stages are generated at order submission and cannot be supplemented manually.");
        if (!Enum.IsDefined(paymentTiming) || paymentTiming == ContractPaymentTiming.Staged ||
            (contract.PaymentTiming == ContractPaymentTiming.Staged && paymentTiming == ContractPaymentTiming.Unspecified) ||
            (contract.PaymentTiming == ContractPaymentTiming.BeforeDelivery && paymentTiming != ContractPaymentTiming.BeforeDelivery) ||
            (contract.PaymentTiming == ContractPaymentTiming.AfterAcceptance && paymentTiming == ContractPaymentTiming.BeforeDelivery))
            throw new InvalidOperationException("Milestone payment timing must match the contract's structured payment terms.");
        if (paymentTiming == ContractPaymentTiming.BeforeDelivery && !invoiceRequirementConfirmed)
            throw new InvalidOperationException("Before-delivery milestones require explicit confirmation of the invoice requirement.");
        if (amount <= 0 || string.IsNullOrWhiteSpace(trigger) || trigger.Trim().Length > 200 || dueDate is { } statedDate && statedDate == default)
            throw new InvalidOperationException("A milestone needs a positive amount, trigger and a valid planned payment date when provided.");
        await currencies.ValidateAmountScaleAsync(contract.Currency, amount, "Milestone amount", cancellationToken: cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await TouchContractFinancialVersionAsync(contract, cancellationToken);
        await TouchOrderVersionAsync(order, cancellationToken);
        if (await db.PurchaseContractPaymentMilestones.Where(item => item.PurchaseContractId == contractId).SumAsync(item => item.Amount, cancellationToken) + amount > contract.ContractAmount ||
            await db.PurchaseContractPaymentMilestones.Where(item => item.PurchaseOrderId == orderId).SumAsync(item => item.Amount, cancellationToken) + amount > order.TotalAmount)
            throw new InvalidOperationException("Milestones cannot exceed contract or order amount.");
        var milestone = new PurchaseContractPaymentMilestone { PurchaseContractId = contractId, PurchaseOrderId = orderId,
            Amount = amount, Trigger = trigger.Trim(), DueDate = dueDate, RequiresInvoiceBeforePayment = requiresInvoiceBeforePayment,
            PaymentTiming = paymentTiming, InvoiceRequirementConfirmed = invoiceRequirementConfirmed };
        db.PurchaseContractPaymentMilestones.Add(milestone);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return milestone;
    }

    public async Task<SupplierPrepayment> CreateRequestAsync(Guid milestoneId, User actor, bool canRequest,
        CancellationToken cancellationToken = default)
    {
        if (!canRequest) throw new UnauthorizedAccessException("AP clerk permission is required.");
        var milestone = await db.PurchaseContractPaymentMilestones.SingleAsync(item => item.Id == milestoneId, cancellationToken);
        var (contract, order) = await RequireEligibleOrderAsync(milestone.PurchaseContractId, milestone.PurchaseOrderId, cancellationToken);
        if (contract.UsesDutyWorkflow && (contract.AccountsPayableOwnerId != actor.Id ||
            !await PurchaseContractAccess.DutyQueue(db, actor.Id).AnyAsync(c => c.Id == contract.Id, cancellationToken)))
            throw new UnauthorizedAccessException("Claim the AP duty before preparing payment.");
        if (milestone.PaymentTiming == ContractPaymentTiming.AfterAcceptance)
            throw new InvalidOperationException("After-acceptance stages must use ordinary payable payment after receipt and advance offsets, not another supplier advance.");
        if (await db.SupplierPrepayments.AnyAsync(item => item.MilestoneId == milestoneId, cancellationToken))
            throw new InvalidOperationException("A milestone already has a prepayment request.");
        await RequireInvoiceCoverageAsync(milestone, order, cancellationToken);
        var supplier = await db.Suppliers.SingleAsync(item => item.Id == contract.SupplierId, cancellationToken);
        if (!supplier.IsActive || string.IsNullOrWhiteSpace(supplier.BankName) || string.IsNullOrWhiteSpace(supplier.BankAccountName) || string.IsNullOrWhiteSpace(supplier.BankAccount))
            throw new InvalidOperationException("Supplier must be active with complete bank details.");
        var managerId = await db.Projects.Where(item => item.Id == contract.ProjectId).Select(item => item.ManagerId).SingleAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(managerId) || managerId == actor.Id)
            throw new InvalidOperationException("An independent project manager is required.");
        var request = new SupplierPrepayment { MilestoneId = milestoneId, CompanyEntityId = contract.BuyerCompanyEntityId,
            SupplierId = contract.SupplierId, Currency = contract.Currency, Amount = milestone.Amount, RequestedById = actor.Id,
            RecipientBankNameSnapshot = supplier.BankName.Trim(), RecipientAccountNameSnapshot = supplier.BankAccountName.Trim(),
            RecipientBankAccountSnapshot = supplier.BankAccount.Trim() };
        db.SupplierPrepayments.Add(request);
        db.SupplierPrepaymentApprovalTasks.Add(new SupplierPrepaymentApprovalTask { PrepaymentId = request.Id,
            Step = SupplierPrepaymentApprovalStep.ProjectManager, AssigneeId = managerId });
        await db.SaveChangesAsync(cancellationToken);
        return request;
    }

    public async Task<SupplierPrepayment> ApproveAsync(Guid prepaymentId, SupplierPrepaymentApprovalStep step,
        User actor, bool canApproveFinance, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        var request = await db.SupplierPrepayments.SingleAsync(item => item.Id == prepaymentId, cancellationToken);
        if (step == SupplierPrepaymentApprovalStep.Finance &&
            await db.PurchaseContractPaymentMilestones.AnyAsync(m => m.Id == request.MilestoneId && m.PurchaseContract!.UsesDutyWorkflow, cancellationToken) &&
            (request.FinanceOwnerId != actor.Id || !await FinanceQueue(actor.Id).AnyAsync(p => p.Id == prepaymentId, cancellationToken)))
            throw new UnauthorizedAccessException("Explicit finance duty is required.");
        if (request.RequestedById == actor.Id || request.ProjectApprovedById == actor.Id)
            throw new InvalidOperationException("Requestor and prior approver cannot approve this step.");
        if (step == SupplierPrepaymentApprovalStep.ProjectManager && request.Status != SupplierPrepaymentStatus.PendingProjectApproval ||
            step == SupplierPrepaymentApprovalStep.Finance && (request.Status != SupplierPrepaymentStatus.PendingFinanceApproval || !canApproveFinance))
            throw new InvalidOperationException("The requested approval step is not available.");
        if (step == SupplierPrepaymentApprovalStep.ProjectManager &&
            !await SupplierPrepaymentProjectApproval.Actionable(db, actor.Id).AnyAsync(p => p.Id == prepaymentId, cancellationToken))
            throw new InvalidOperationException("Approval task is unavailable to this actor.");
        var task = await db.SupplierPrepaymentApprovalTasks.SingleOrDefaultAsync(item => item.PrepaymentId == prepaymentId && item.Step == step, cancellationToken);
        if (step == SupplierPrepaymentApprovalStep.Finance && task == null)
        {
            task = new SupplierPrepaymentApprovalTask { PrepaymentId = prepaymentId, Step = step, AssigneeId = actor.Id };
            db.SupplierPrepaymentApprovalTasks.Add(task);
        }
        if (task == null || task.Approved.HasValue || (step == SupplierPrepaymentApprovalStep.ProjectManager && task.AssigneeId != actor.Id))
            throw new InvalidOperationException("Approval task is unavailable to this actor.");
        if (step == SupplierPrepaymentApprovalStep.Finance) task.AssigneeId = actor.Id;
        task.Approved = true;
        task.ActedById = actor.Id;
        task.ActedAt = DateTime.UtcNow;
        task.Version++;
        if (step == SupplierPrepaymentApprovalStep.ProjectManager)
        {
            request.ProjectApprovedById = actor.Id;
            request.Status = SupplierPrepaymentStatus.PendingFinanceApproval;
        }
        else
        {
            request.FinanceApprovedById = actor.Id;
            request.Status = SupplierPrepaymentStatus.Approved;
        }
        request.Version++;
        await db.SaveChangesAsync(cancellationToken);
        if (await db.PurchaseContractPaymentMilestones.AnyAsync(m => m.Id == request.MilestoneId && m.PurchaseContract!.UsesDutyWorkflow, cancellationToken))
        {
            var finance = request.Status == SupplierPrepaymentStatus.PendingFinanceApproval;
            var eligible = await DutyAssignment.EligibleAsync(db,
                finance ? AppPermissionNames.CanApprovePayments : AppPermissionNames.CanExecutePayments,
                user => (finance ? FinanceQueue(user) : CashierQueue(user)).Where(p => p.Id == request.Id), cancellationToken);
            var owner = eligible.Count == 1 ? eligible[0] : null;
            if (finance) request.FinanceOwnerId = owner;
            else request.CashierOwnerId = owner;
            audit.Append("SupplierPrepayment", request.Id.ToString(), "DutyAssignmentEvaluated", actor,
                after: new { request.Status, OwnerId = owner, Outcome = owner != null ? "AutomaticallyAssigned" : eligible.Count == 0 ? "NoEligibleActor" : "ClaimRequired" });
            outbox.Enqueue("SupplierPrepaymentDutyAssigned", new { request.Id, request.Status, OwnerId = owner });
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return request;
    }

    public async Task<SupplierPrepayment> ExecuteAsync(Guid prepaymentId, int sourceAccountId, int advanceAccountId,
        string? bankReference, string voucherPath, User actor, bool canExecute, CancellationToken cancellationToken = default)
    {
        if (!canExecute || string.IsNullOrWhiteSpace(voucherPath))
            throw new InvalidOperationException("Only an authorized cashier can register an external payment, and the original payment voucher is required.");
        var reference = string.IsNullOrWhiteSpace(bankReference) ? null : bankReference.Trim();
        if (reference?.Length > 100)
            throw new InvalidOperationException("Bank transfer reference cannot exceed 100 characters.");
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        var request = await db.SupplierPrepayments.Include(item => item.Milestone).SingleAsync(item => item.Id == prepaymentId, cancellationToken);
        if (await db.PurchaseContracts.AnyAsync(c => c.Id == request.Milestone!.PurchaseContractId && c.UsesDutyWorkflow, cancellationToken) &&
            (request.CashierOwnerId != actor.Id || !await CashierQueue(actor.Id).AnyAsync(p => p.Id == prepaymentId, cancellationToken)))
            throw new UnauthorizedAccessException("Claim the independent cashier duty before execution.");
        if (request.Status != SupplierPrepaymentStatus.Approved || request.RequestedById == actor.Id || request.ProjectApprovedById == actor.Id || request.FinanceApprovedById == actor.Id)
            throw new InvalidOperationException("Prepayment requires independent approvals before cashier execution.");
        var prefix = $"business-attachments/{actor.Id}/supplier-prepayments/{request.Id:D}/";
        var path = voucherPath.Trim();
        if (actor.Id.Contains('/') || actor.Id.Contains('\\') || !path.StartsWith(prefix, StringComparison.Ordinal) ||
            path[prefix.Length..] != Path.GetFileName(path) ||
            !new[] { ".pdf", ".jpg", ".jpeg", ".png" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Register an authorized private voucher for this prepayment and cashier before execution.");
        var attachment = await db.Attachments.SingleOrDefaultAsync(item => item.StorageArea == AttachmentStorageArea.Vault &&
            item.StoragePath == path && item.UploadedById == actor.Id && item.DeletedAt == null &&
            item.ScanStatus != AttachmentScanStatus.Rejected && item.Size > 0 && item.Sha256.Length == 64, cancellationToken);
        if (attachment == null) throw new InvalidOperationException("The cashier's private voucher is not registered.");
        string physicalPath;
        try { physicalPath = storage.GetVaultSubfolderFilePhysicalPath(path, prefix[..^1]); }
        catch (ArgumentException) { throw new InvalidOperationException("The voucher path is invalid."); }
        if (!File.Exists(physicalPath) || new FileInfo(physicalPath).Length != attachment.Size || attachment.Size > 20 * 1024 * 1024)
            throw new InvalidOperationException("The registered voucher is missing or its size has changed.");
        await using (var file = File.OpenRead(physicalPath))
        {
            var signature = new byte[8];
            var read = await file.ReadAsync(signature, cancellationToken);
            var extension = Path.GetExtension(path);
            var valid = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? read >= 5 && signature.AsSpan(0, 5).SequenceEqual("%PDF-"u8) :
                extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ? read == 8 && signature.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) :
                read >= 3 && signature.AsSpan(0, 3).SequenceEqual(new byte[] { 255, 216, 255 });
            if (!valid) throw new InvalidOperationException("Voucher content does not match its file type.");
            file.Position = 0;
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
            if (!string.Equals(digest, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The registered voucher content has changed.");
        }
        await PurchaseOrderCashGuard.RequireCapacityAsync(db, new Dictionary<Guid, decimal> { [request.Milestone!.PurchaseOrderId] = request.Amount },
            request.CompanyEntityId, request.SupplierId, request.Currency, cancellationToken);
        var (_, order) = await RequireEligibleOrderAsync(request.Milestone.PurchaseContractId, request.Milestone.PurchaseOrderId, cancellationToken);
        await RequireInvoiceCoverageAsync(request.Milestone, order, cancellationToken);
        var source = await db.FinanceAccounts.SingleAsync(item => item.Id == sourceAccountId, cancellationToken);
        var advance = await RequireAdvanceAccountAsync(advanceAccountId, request, cancellationToken);
        if (source.Id == advance.Id || source.CompanyEntityId != request.CompanyEntityId || source.Currency != request.Currency || source.AccountType != FinanceAccountType.Asset || source.IsArchived || source.IsSupplierAdvanceAccount)
            throw new InvalidOperationException("Source must be an active matching-currency cash/bank asset account.");
        var ledger = new Transaction { Description = $"Supplier advance {request.Id}", SourceAccountId = source.Id,
            DestinationAccountId = advance.Id, Amount = request.Amount, ExchangeRate = 1,
            PaymentVoucherPath = voucherPath.Trim(), TransactionTime = DateTime.UtcNow };
        db.Transactions.Add(ledger);
        request.LedgerTransaction = ledger;
        request.AdvanceAccountId = advance.Id;
        request.BankTransferReference = reference;
        request.PaymentVoucherPath = voucherPath.Trim();
        request.ExecutedById = actor.Id;
        request.PaidAt = DateTime.UtcNow;
        request.Status = SupplierPrepaymentStatus.Paid;
        request.Version++;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return request;
    }

    public async Task<SupplierAdvanceOffset> ProposeOffsetAsync(Guid prepaymentId, Guid payableId, decimal amount,
        User actor, bool canRequest, CancellationToken cancellationToken = default)
    {
        if (!canRequest || amount <= 0) throw new InvalidOperationException("AP clerk and positive offset amount required.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var request = await db.SupplierPrepayments.SingleAsync(item => item.Id == prepaymentId, cancellationToken);
        if (await db.PurchaseContractPaymentMilestones.AnyAsync(m => m.Id == request.MilestoneId && m.PurchaseContract!.UsesDutyWorkflow, cancellationToken) &&
            (request.RequestedById != actor.Id || !await PurchaseContractAccess.WithExplicitDuty(db, AppPermissionNames.CanCreatePayments, DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id, cancellationToken) ||
             !await PurchaseContractAccess.WithExplicitDuty(db, AppPermissionNames.CanViewPayables, DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id, cancellationToken)))
            throw new UnauthorizedAccessException("Only the assigned AP requestor can prepare offsets.");
        var payable = await db.Payables.Include(item => item.DeliveryAcceptance).SingleAsync(item => item.Id == payableId, cancellationToken);
        if (request.Status != SupplierPrepaymentStatus.Paid || payable.Status is PayableStatus.Cancelled or PayableStatus.Settled ||
            payable.DeliveryAcceptance?.Status != DeliveryAcceptanceStatus.Approved ||
            payable.DeliveryAcceptance.PurchaseOrderId != (await db.PurchaseContractPaymentMilestones.Where(item => item.Id == request.MilestoneId).Select(item => item.PurchaseOrderId).SingleAsync(cancellationToken)) ||
            payable.SupplierId != request.SupplierId || payable.BuyerCompanyEntityId != request.CompanyEntityId || payable.Currency != request.Currency)
            throw new InvalidOperationException("Only an accepted, matching order payable can consume this advance.");
        await currencies.ValidateAmountScaleAsync(request.Currency, amount, "Advance offset", cancellationToken: cancellationToken);
        var reservedAdvance = await db.SupplierAdvanceOffsets.Where(item => item.PrepaymentId == prepaymentId && item.Status == SupplierAdvanceOffsetStatus.Proposed).SumAsync(item => item.Amount, cancellationToken);
        var reservedPayable = await db.SupplierAdvanceOffsets.Where(item => item.PayableId == payableId && item.Status == SupplierAdvanceOffsetStatus.Proposed).SumAsync(item => item.Amount, cancellationToken);
        var paymentReserved = await db.PaymentSettlements.Where(item => item.PayableId == payableId && item.Status == PaymentSettlementStatus.Reserved).SumAsync(item => item.Amount, cancellationToken);
        if (amount > request.Amount - request.OffsetAmount - reservedAdvance || amount > payable.OriginalAmount - payable.SettledAmount - reservedPayable - paymentReserved)
            throw new InvalidOperationException("Offset exceeds remaining advance or payable balance.");
        var offset = new SupplierAdvanceOffset { PrepaymentId = prepaymentId, PayableId = payableId, Amount = amount, ProposedById = actor.Id };
        db.SupplierAdvanceOffsets.Add(offset);
        await TouchPrepaymentVersionAsync(request, cancellationToken);
        await TouchPayableVersionAsync(payable, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return offset;
    }

    public async Task<SupplierAdvanceOffset> ConfirmOffsetAsync(Guid offsetId, int advanceAccountId, int payableAccountId,
        User actor, bool canApproveFinance, CancellationToken cancellationToken = default)
    {
        if (!canApproveFinance) throw new UnauthorizedAccessException("Finance approval is required.");
        var offset = await db.SupplierAdvanceOffsets.Include(item => item.Prepayment).Include(item => item.Payable).SingleAsync(item => item.Id == offsetId, cancellationToken);
        var request = offset.Prepayment!;
        var payable = offset.Payable!;
        if (await db.PurchaseContractPaymentMilestones.AnyAsync(m => m.Id == request.MilestoneId && m.PurchaseContract!.UsesDutyWorkflow, cancellationToken) &&
            !await PurchaseContractAccess.WithExplicitDuty(db, AppPermissionNames.CanApprovePayments, DateTimeOffset.UtcNow).AnyAsync(u => u.Id == actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Explicit independent finance duty is required.");
        if (offset.Status != SupplierAdvanceOffsetStatus.Proposed || request.Status != SupplierPrepaymentStatus.Paid || actor.Id == offset.ProposedById || actor.Id == request.RequestedById)
            throw new InvalidOperationException("An independent finance reviewer must confirm a pending offset.");
        if (request.AdvanceAccountId != advanceAccountId) throw new InvalidOperationException("Offset must consume the originally posted advance account.");
        var advance = await RequireAdvanceAccountAsync(advanceAccountId, request, cancellationToken);
        var liability = await db.FinanceAccounts.SingleAsync(item => item.Id == payableAccountId, cancellationToken);
        if (liability.AccountType != FinanceAccountType.Liability || liability.IsArchived || liability.CompanyEntityId != request.CompanyEntityId || liability.Currency != request.Currency)
            throw new InvalidOperationException("A matching active payable liability account is required.");
        if (payable.Status is PayableStatus.Cancelled or PayableStatus.Settled || !await db.DeliveryAcceptances.AnyAsync(item => item.Id == payable.DeliveryAcceptanceId && item.Status == DeliveryAcceptanceStatus.Approved, cancellationToken))
            throw new InvalidOperationException("Payable must still be open after acceptance.");
        var otherAdvance = await db.SupplierAdvanceOffsets.Where(item => item.PrepaymentId == request.Id && item.Id != offset.Id && item.Status == SupplierAdvanceOffsetStatus.Proposed).SumAsync(item => item.Amount, cancellationToken);
        var otherPayable = await db.SupplierAdvanceOffsets.Where(item => item.PayableId == payable.Id && item.Id != offset.Id && item.Status == SupplierAdvanceOffsetStatus.Proposed).SumAsync(item => item.Amount, cancellationToken);
        var paymentReserved = await db.PaymentSettlements.Where(item => item.PayableId == payable.Id && item.Status == PaymentSettlementStatus.Reserved).SumAsync(item => item.Amount, cancellationToken);
        if (offset.Amount > request.Amount - request.OffsetAmount - otherAdvance || offset.Amount > payable.OriginalAmount - payable.SettledAmount - otherPayable - paymentReserved)
            throw new InvalidOperationException("Offset exceeds available balance.");
        if (offset.Amount > request.Amount - request.OffsetAmount || offset.Amount > payable.OriginalAmount - payable.SettledAmount - paymentReserved)
            throw new InvalidOperationException("Offset exceeds remaining advance or payable reservation.");
        var settledCash = await db.PaymentSettlements.Where(item => item.PayableId == payable.Id && item.Status == PaymentSettlementStatus.Settled).SumAsync(item => item.Amount, cancellationToken);
        var settledOffsets = await db.SupplierAdvanceOffsets.Where(item => item.PayableId == payable.Id && item.Status == SupplierAdvanceOffsetStatus.Confirmed).SumAsync(item => item.Amount, cancellationToken);
        if (payable.SettledAmount != settledCash + settledOffsets)
            throw new InvalidOperationException("Payable settlement balance is inconsistent; reconcile cash settlements before offset.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await TouchPrepaymentVersionAsync(request, cancellationToken);
        await TouchPayableVersionAsync(payable, cancellationToken);
        var ledger = new Transaction { Description = $"Supplier advance offset {offset.Id}", SourceAccountId = advance.Id,
            DestinationAccountId = liability.Id, Amount = offset.Amount, ExchangeRate = 1, TransactionTime = DateTime.UtcNow };
        db.Transactions.Add(ledger);
        offset.LedgerTransaction = ledger;
        offset.ConfirmedById = actor.Id;
        offset.ConfirmedAt = DateTime.UtcNow;
        offset.Status = SupplierAdvanceOffsetStatus.Confirmed;
        request.OffsetAmount += offset.Amount;
        payable.SettledAmount += offset.Amount;
        payable.Status = payable.SettledAmount == payable.OriginalAmount ? PayableStatus.Settled : PayableStatus.PartiallySettled;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return offset;
    }

    private async Task TouchContractFinancialVersionAsync(PurchaseContract contract, CancellationToken ct)
    {
        var expected = contract.FinancialVersion;
        var count = await db.PurchaseContracts.Where(item => item.Id == contract.Id && item.FinancialVersion == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.FinancialVersion, item => item.FinancialVersion + 1), ct);
        if (count != 1) throw new DbUpdateConcurrencyException("Purchase contract milestone total changed concurrently.");
        SynchronizeVersion(db.Entry(contract).Property(item => item.FinancialVersion), expected + 1);
    }

    private async Task TouchOrderVersionAsync(PurchaseOrder order, CancellationToken ct)
    {
        var expected = order.Version;
        var count = await db.PurchaseOrders.Where(item => item.Id == order.Id && item.Version == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1), ct);
        if (count != 1) throw new DbUpdateConcurrencyException("Purchase order milestone total changed concurrently.");
        SynchronizeVersion(db.Entry(order).Property(item => item.Version), expected + 1);
    }

    private async Task TouchPrepaymentVersionAsync(SupplierPrepayment request, CancellationToken ct)
    {
        var expected = request.Version;
        var count = await db.SupplierPrepayments.Where(item => item.Id == request.Id && item.Version == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1), ct);
        if (count != 1) throw new DbUpdateConcurrencyException("Supplier advance balance changed concurrently.");
        SynchronizeVersion(db.Entry(request).Property(item => item.Version), expected + 1);
    }

    private async Task TouchPayableVersionAsync(Payable payable, CancellationToken ct)
    {
        var expected = payable.Version;
        var count = await db.Payables.Where(item => item.Id == payable.Id && item.Version == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1), ct);
        if (count != 1) throw new DbUpdateConcurrencyException("Payable settlement balance changed concurrently.");
        SynchronizeVersion(db.Entry(payable).Property(item => item.Version), expected + 1);
    }

    private static void SynchronizeVersion(Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry property, long value)
    {
        property.CurrentValue = value;
        property.OriginalValue = value;
        property.IsModified = false;
    }

    private async Task RequireInvoiceCoverageAsync(PurchaseContractPaymentMilestone milestone, PurchaseOrder order, CancellationToken ct)
    {
        if (!milestone.RequiresInvoiceBeforePayment) return;
        var supplierId = order.SupplierId;
        var currency = order.Currency;
        var orderId = order.Id.ToString();
        var invoiced = await db.SupplierInvoices.Where(item => item.PurchaseOrderId == order.Id &&
                item.SupplierId == supplierId && item.Currency == currency && !item.IsUatSimulation &&
                item.RegisteredById != order.RequestedById && item.Attachment != null &&
                item.Attachment.StorageArea == AttachmentStorageArea.Vault && item.Attachment.DeletedAt == null &&
                item.Attachment.ScanStatus != AttachmentScanStatus.Rejected &&
                db.AttachmentLinks.Any(link => link.AttachmentId == item.AttachmentId &&
                    link.OwnerType == AttachmentOwnerType.PurchaseOrder && link.OwnerId == orderId &&
                    link.Category == AttachmentCategory.Invoice && link.RemovedAt == null))
            .SumAsync(item => item.GrossAmount, ct);
        var required = await db.PurchaseContractPaymentMilestones.Where(item => item.PurchaseOrderId == order.Id &&
                item.RequiresInvoiceBeforePayment && (item.Id == milestone.Id ||
                    db.SupplierPrepayments.Any(request => request.MilestoneId == item.Id && request.Status != SupplierPrepaymentStatus.Rejected)))
            .SumAsync(item => item.Amount, ct);
        if (invoiced < required)
            throw new InvalidOperationException("Registered real supplier invoices do not cover all requested invoice-required milestones for this order.");
    }

    private async Task<FinanceAccount> RequireAdvanceAccountAsync(int id, SupplierPrepayment request, CancellationToken ct)
    {
        var account = await db.FinanceAccounts.SingleAsync(item => item.Id == id, ct);
        if (account.AccountType != FinanceAccountType.Asset || !account.IsSupplierAdvanceAccount || account.IsArchived ||
            account.CompanyEntityId != request.CompanyEntityId || account.Currency != request.Currency)
            throw new InvalidOperationException("Configure an active dedicated supplier prepayment asset account in the same company and currency.");
        return account;
    }

    private async Task<(PurchaseContract Contract, PurchaseOrder Order)> RequireMilestoneOrderAsync(Guid contractId, Guid orderId, CancellationToken ct)
    {
        var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == contractId, ct);
        var order = await db.PurchaseOrders.SingleAsync(item => item.Id == orderId, ct);
        if (contract.Status != PurchaseContractStatus.Active || contract.EffectiveUntil?.Date < DateTime.UtcNow.Date ||
            order.PurchaseContractId != contract.Id || order.TotalAmount <= 0 ||
            order.BusinessStatus is not (PurchaseOrderBusinessStatus.ProjectApproval or PurchaseOrderBusinessStatus.ProcurementReview or
                PurchaseOrderBusinessStatus.FinanceReview or PurchaseOrderBusinessStatus.Approved or
                PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted) ||
            order.ApprovalStatus is not (PurchaseOrderApprovalStatus.Pending or PurchaseOrderApprovalStatus.Approved) ||
            (order.ApprovalStatus == PurchaseOrderApprovalStatus.Pending && order.SubmittedAt == null) ||
            contract.BuyerCompanyEntityId != order.BuyerCompanyEntityId || contract.SupplierId != order.SupplierId ||
            contract.Currency != order.Currency ||
            (order.ApprovalStatus == PurchaseOrderApprovalStatus.Pending &&
                (!await db.PurchaseOrderLines.AnyAsync(line => line.PurchaseOrderId == orderId, ct) ||
                 await db.PurchaseOrderLines.Where(line => line.PurchaseOrderId == orderId).SumAsync(line => line.GrossAmount, ct) != order.TotalAmount)))
            throw new InvalidOperationException("An active contract and its submitted, amount-stable matching order are required.");
        return (contract, order);
    }

    private async Task<(PurchaseContract Contract, PurchaseOrder Order)> RequireEligibleOrderAsync(Guid contractId, Guid orderId, CancellationToken ct)
    {
        var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == contractId, ct);
        var order = await db.PurchaseOrders.SingleAsync(item => item.Id == orderId, ct);
        if (contract.Status != PurchaseContractStatus.Active || contract.EffectiveUntil?.Date < DateTime.UtcNow.Date ||
            order.PurchaseContractId != contract.Id || order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted or PurchaseOrderBusinessStatus.Accepted) ||
            order.ApprovalStatus != PurchaseOrderApprovalStatus.Approved || contract.BuyerCompanyEntityId != order.BuyerCompanyEntityId ||
            contract.SupplierId != order.SupplierId || contract.Currency != order.Currency)
            throw new InvalidOperationException("An active contract and its approved matching-company, supplier and currency purchase order are required.");
        return (contract, order);
    }
}
