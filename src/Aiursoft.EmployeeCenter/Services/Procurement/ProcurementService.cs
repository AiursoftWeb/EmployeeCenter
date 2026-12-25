using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public partial class ProcurementService(
    EmployeeCenterDbContext dbContext,
    DocumentSequenceService sequenceService,
    ProjectFinanceService projectFinanceService,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService,
    AttachmentService? attachmentService = null,
    StorageService? storageService = null) : IScopedDependency
{
    public async Task<Supplier> CreateSupplierAsync(
        string code,
        string legalName,
        string? shortName,
        string? taxIdentifier,
        string? contactName,
        string? contactInfo,
        string? bankName,
        string? bankAccount,
        string? bankAccountName,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var normalizedCode = code.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(normalizedCode) || string.IsNullOrWhiteSpace(legalName))
            throw new InvalidOperationException("Supplier code and legal name are required.");
        if (await dbContext.Suppliers.AsNoTracking().AnyAsync(item => item.Code == normalizedCode, cancellationToken))
            throw new SupplierCodeConflictException();
        var supplier = new Supplier
        {
            Code = normalizedCode,
            LegalName = legalName.Trim(),
            ShortName = shortName?.Trim(),
            TaxIdentifier = NormalizeOptional(taxIdentifier),
            ContactName = contactName?.Trim(),
            ContactInfo = contactInfo?.Trim(),
            BankName = bankName?.Trim(),
            BankAccount = NormalizeOptional(bankAccount),
            BankAccountName = bankAccountName?.Trim()
        };
        dbContext.Suppliers.Add(supplier);
        var audit = auditService.Append("Supplier", supplier.Id.ToString(), "Created", actor, after: new { supplier.Code, supplier.LegalName, supplier.TaxIdentifier });
        var message = outboxService.Enqueue("SupplierCreated", new { supplier.Id, supplier.Code });
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            dbContext.Entry(supplier).State = EntityState.Detached;
            dbContext.Entry(audit).State = EntityState.Detached;
            dbContext.Entry(message).State = EntityState.Detached;
            if (IsSupplierCodeConflict(exception)) throw new SupplierCodeConflictException(exception);
            throw;
        }
        return supplier;
    }

    private static bool IsSupplierCodeConflict(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 } sqlite &&
        sqlite.Message.Contains("Suppliers.Code", StringComparison.OrdinalIgnoreCase) ||
        exception.InnerException is MySqlException { Number: 1062 } mysql &&
        mysql.Message.Contains("IX_Suppliers_Code", StringComparison.OrdinalIgnoreCase);

    public async Task<Supplier> UpdateSupplierBankDetailsAsync(
        int supplierId, long expectedVersion, string bankName, string accountName, string bankAccount,
        string reason, User actor, CancellationToken cancellationToken = default)
    {
        static string Required(string? value, int maxLength, string field)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maxLength)
                throw new InvalidOperationException($"Enter a valid {field} (at most {maxLength} characters).");
            return value.Trim();
        }

        var normalizedBankName = Required(bankName, 200, "bank name");
        var normalizedAccountName = Required(accountName, 100, "account name");
        var normalizedAccount = Required(bankAccount, 100, "bank account");
        var normalizedReason = Required(reason, 500, "reason");
        ArgumentNullException.ThrowIfNull(actor);

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken) : null;
        var supplier = await dbContext.Suppliers.SingleOrDefaultAsync(item => item.Id == supplierId, cancellationToken)
            ?? throw new KeyNotFoundException("Supplier not found.");
        if (!supplier.IsActive)
            throw new InvalidOperationException("Only active suppliers can have bank details updated.");
        if (supplier.Version != expectedVersion)
            throw new DbUpdateConcurrencyException("Supplier changed concurrently. Refresh and try again.");
        if (supplier.BankName == normalizedBankName && supplier.BankAccountName == normalizedAccountName && supplier.BankAccount == normalizedAccount)
            throw new InvalidOperationException("Supplier bank details are unchanged.");
        if (normalizedReason.Contains(normalizedAccount, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(supplier.BankAccount) && normalizedReason.Contains(supplier.BankAccount, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Do not include bank account numbers in the change reason.");
        if (await dbContext.SupplierPrepayments.AnyAsync(item => item.SupplierId == supplierId &&
                (item.Status == SupplierPrepaymentStatus.PendingProjectApproval ||
                 item.Status == SupplierPrepaymentStatus.PendingFinanceApproval ||
                 item.Status == SupplierPrepaymentStatus.Approved), cancellationToken))
            throw new InvalidOperationException("Supplier bank details cannot change while a prepayment awaits approval or execution.");

        var oldBankName = supplier.BankName;
        var oldAccountName = supplier.BankAccountName;
        var oldMaskedAccount = MaskBankAccount(supplier.BankAccount);
        if (dbContext.Database.IsRelational())
        {
            var updated = await dbContext.Suppliers.Where(item => item.Id == supplierId && item.IsActive && item.Version == expectedVersion)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, expectedVersion + 1), cancellationToken);
            if (updated != 1)
                throw new DbUpdateConcurrencyException("Supplier changed concurrently. Refresh and try again.");
            Synchronize(dbContext.Entry(supplier).Property(item => item.Version), expectedVersion + 1);
        }
        supplier.BankName = normalizedBankName;
        supplier.BankAccountName = normalizedAccountName;
        supplier.BankAccount = normalizedAccount;
        supplier.UpdateTime = DateTime.UtcNow;
        auditService.Append("Supplier", supplier.Id.ToString(), "BankDetailsUpdated", actor,
            before: new { BankName = oldBankName, AccountName = oldAccountName, BankAccount = oldMaskedAccount },
            after: new { BankName = normalizedBankName, AccountName = normalizedAccountName, BankAccount = MaskBankAccount(normalizedAccount) },
            metadata: new { Reason = normalizedReason });
        outboxService.Enqueue("SupplierBankDetailsUpdated", new { supplier.Id, ActorId = actor.Id });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return supplier;
    }

    private static string MaskBankAccount(string? account) =>
        string.IsNullOrEmpty(account) ? "" : "****" + account[^Math.Min(4, account.Length)..];

    public async Task<PurchaseContract> CreateContractAsync(
        int projectId,
        int supplierId,
        int buyerCompanyEntityId,
        int? archiveContractId,
        string? externalContractNo,
        string name,
        decimal amount,
        string currency,
        DateTime signedAt,
        DateTime? effectiveUntil,
        string? paymentTerms,
        User actor,
        bool canViewPrivateArchives,
        CancellationToken cancellationToken = default, ContractPaymentTiming paymentTiming = ContractPaymentTiming.Unspecified,
        IReadOnlyList<ContractPaymentPlanStage>? stages = null)
    {
        var project = await dbContext.Projects.SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken)
            ?? throw new InvalidOperationException("Select an existing project.");
        if (project.ManagerId != actor.Id || !await PurchaseContractAccess.WithPermission(dbContext,
                AppPermissionNames.CanCreatePurchaseContracts).AnyAsync(user => user.Id == actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the actual project manager with contract creation permission can create this contract.");
        if (project.Status != ProjectStatus.Active || project.OwningCompanyEntityId != buyerCompanyEntityId)
            throw new InvalidOperationException("Purchase contracts require an active project and its owning company entity.");
        if (!await dbContext.CompanyEntities.AnyAsync(item => item.Id == buyerCompanyEntityId &&
                item.IsActive && item.CanOwnProjects, cancellationToken))
            throw new InvalidOperationException("Select an active buyer with the owning company role.");
        var normalizedCurrency = await currencyService.RequireActiveAsync(currency, cancellationToken);
        if (project.Currency != normalizedCurrency)
            throw new InvalidOperationException("Purchase contract currency must match the project currency.");
        if (!await dbContext.Suppliers.AnyAsync(item => item.Id == supplierId && item.IsActive, cancellationToken))
            throw new InvalidOperationException("Select an active supplier.");
        ValidatePaymentTiming(paymentTerms, paymentTiming);
        if (amount <= 0 || signedAt == default || effectiveUntil?.Date < signedAt.Date)
            throw new InvalidOperationException("Enter a valid purchase contract amount and date range.");
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200 ||
            externalContractNo?.Trim().Length > 100 || paymentTerms?.Trim().Length > 1000)
            throw new InvalidOperationException("Enter a valid contract name, external number and payment terms.");
        await currencyService.ValidateAmountScaleAsync(project.Currency, amount, "Purchase contract amount", cancellationToken: cancellationToken);
        if (archiveContractId.HasValue && !await dbContext.Contracts.AnyAsync(item =>
                item.Id == archiveContractId && (item.IsPublic || canViewPrivateArchives), cancellationToken))
            throw new InvalidOperationException("Select a contract archive file you are allowed to view.");
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (paymentTiming is ContractPaymentTiming.BeforeDelivery or ContractPaymentTiming.Staged)
            await projectFinanceService.ValidateNewPrepaymentDraftBudgetAsync(projectId, amount, project.Currency, cancellationToken);
        var createdAtUtc = DateTime.UtcNow;
        var contract = new PurchaseContract
        {
            ProjectId = projectId,
            SupplierId = supplierId,
            BuyerCompanyEntityId = buyerCompanyEntityId,
            ArchiveContractId = archiveContractId,
            ContractNo = await sequenceService.NextPurchaseContractNoAsync(buyerCompanyEntityId, cancellationToken, createdAtUtc),
            CreationTime = createdAtUtc,
            ExternalContractNo = string.IsNullOrWhiteSpace(externalContractNo) ? null : externalContractNo.Trim(),
            Name = name.Trim(),
            ContractAmount = amount,
            Currency = project.Currency,
            SignedAt = signedAt.Date,
            EffectiveUntil = effectiveUntil?.Date,
            PaymentTerms = paymentTerms?.Trim(),
            PaymentTiming = paymentTiming,
            RequiresOwnerConfirmation = true,
            UsesDutyWorkflow = true,
            CreatedById = actor.Id
        };
        if (stages != null)
        {
            if (paymentTiming != ContractPaymentTiming.Staged &&
                (stages.Count != 1 || stages[0].Percentage != 100m || stages[0].FixedAmount.HasValue))
                throw new InvalidOperationException("简单付款计划必须只有一个 100% 节点，请选择分期计划配置多个节点。");
            await ValidateStagesAsync(contract, stages, cancellationToken);
            contract.PaymentPlanJson = System.Text.Json.JsonSerializer.Serialize(stages);
        }
        dbContext.PurchaseContracts.Add(contract);
        auditService.Append("PurchaseContract", contract.Id.ToString(), "Created", actor, after: new { contract.ContractNo, contract.ExternalContractNo, projectId, supplierId, amount, contract.Currency });
        outboxService.Enqueue("PurchaseContractCreated", new { contract.Id, contract.ContractNo, projectId });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return contract;
    }

    public async Task DeleteContractDraftAsync(Guid contractId, long expectedVersion, string reason,
        User actor, bool canManagePurchaseContracts, CancellationToken cancellationToken = default)
    {
        if (!canManagePurchaseContracts || actor == null || string.IsNullOrWhiteSpace(actor.Id))
            throw new UnauthorizedAccessException("Purchase contract management permission is required.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new InvalidOperationException("A deletion reason (up to 1000 characters) is required.");
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken) : null;
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (!await PurchaseContractAccess.CanEditAsync(dbContext, contract, actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the creating project manager can edit or submit this contract.");
        if (contract.Version != expectedVersion)
            throw new DbUpdateConcurrencyException("The purchase contract changed concurrently. Refresh and try again.");
        if (contract.Status != PurchaseContractStatus.Draft || contract.ConfirmationAssigneeId != null ||
            (contract.UsesDutyWorkflow && contract.DutyStage is not (ProcurementDutyStage.Draft or ProcurementDutyStage.Returned)))
            throw new InvalidOperationException("Only unsubmitted, unactivated draft purchase contracts can be deleted.");
        if (await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == contractId, cancellationToken) ||
            await dbContext.PurchaseContractPaymentMilestones.AnyAsync(item => item.PurchaseContractId == contractId, cancellationToken))
            throw new InvalidOperationException("A draft referenced by any purchase order or payment milestone cannot be deleted.");
        if (dbContext.Database.IsRelational())
        {
            var updated = await dbContext.PurchaseContracts.Where(item => item.Id == contractId &&
                    item.Version == expectedVersion && item.Status == PurchaseContractStatus.Draft)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, expectedVersion + 1), cancellationToken);
            if (updated != 1) throw new DbUpdateConcurrencyException("The purchase contract changed concurrently. Refresh and try again.");
            Synchronize(dbContext.Entry(contract).Property(item => item.Version), expectedVersion + 1);
        }
        var deletedAt = DateTime.UtcNow;
        await projectFinanceService.ReleaseContractAsync(contract, cancellationToken);
        contract.Status = PurchaseContractStatus.Cancelled;
        contract.UpdateTime = deletedAt;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "DraftDeleted", actor,
            before: new { contract.ContractNo, Status = PurchaseContractStatus.Draft, Version = expectedVersion },
            after: new { contract.ContractNo, contract.Status },
            metadata: new { Reason = reason.Trim(), DeletedAtUtc = deletedAt });
        outboxService.Enqueue("PurchaseContractDraftDeleted", new
        {
            contract.Id, contract.ContractNo, ActorId = actor.Id, Reason = reason.Trim(), DeletedAtUtc = deletedAt
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task CancelContractAsync(Guid contractId, long expectedVersion, string reason, User actor, CancellationToken ct = default)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(ct) : null;
        var contract = await dbContext.PurchaseContracts.Include(item => item.Project).SingleAsync(item => item.Id == contractId, ct);
        if (!await PurchaseContractAccess.CanEditAsync(dbContext, contract, actor.Id, ct))
            throw new UnauthorizedAccessException("Only the creating project manager can cancel this arrangement.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("The purchase contract changed concurrently.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000) throw new InvalidOperationException("Record a cancellation reason.");
        if (contract.Status is not (PurchaseContractStatus.Draft or PurchaseContractStatus.Active) ||
            await projectFinanceService.GetContractReservationAsync(contract.Id, ct) == null)
            throw new InvalidOperationException("Only budget-linked arrangements can use this cancellation. Historical financial facts require explicit reconciliation.");
        if (await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == contractId, ct) ||
            await dbContext.PurchaseContractPaymentMilestones.AnyAsync(item => item.PurchaseContractId == contractId, ct))
            throw new InvalidOperationException("Arrangements with orders or financial milestones require reconciliation; cancellation cannot silently undo historical money.");
        await projectFinanceService.ReleaseContractAsync(contract, ct);
        contract.Status = PurchaseContractStatus.Cancelled;
        contract.ConfirmationAssigneeId = null;
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "Cancelled", actor, metadata: new { Reason = reason.Trim() });
        outboxService.Enqueue("PurchaseContractCancelled", new { contract.Id });
        await dbContext.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    public async Task SaveContractStagesAsync(Guid contractId, long expectedVersion,
        IReadOnlyList<ContractPaymentPlanStage> stages, User actor, CancellationToken cancellationToken = default)
    {
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (!await PurchaseContractAccess.CanEditAsync(dbContext, contract, actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the creating project manager can edit or submit this contract.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("The purchase contract changed concurrently.");
        if (contract.Status != PurchaseContractStatus.Draft || contract.ConfirmationAssigneeId != null ||
            (contract.UsesDutyWorkflow && contract.DutyStage is not (ProcurementDutyStage.Draft or ProcurementDutyStage.Returned)))
            throw new InvalidOperationException("Only an unsubmitted draft payment plan can be changed.");
        await ValidateStagesAsync(contract, stages, cancellationToken);
        contract.PaymentPlanJson = System.Text.Json.JsonSerializer.Serialize(stages);
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "StructuredStagesSaved", actor, after: stages);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ValidateStagesAsync(PurchaseContract contract, IReadOnlyList<ContractPaymentPlanStage> stages,
        CancellationToken cancellationToken)
    {
        var timing = contract.PaymentTiming;
        if (stages.Count is < 1 or > 20 || stages.Any(stage => stage == null ||
                stage.Timing is not (ContractPaymentTiming.BeforeDelivery or ContractPaymentTiming.AfterAcceptance) ||
                string.IsNullOrWhiteSpace(stage.Trigger) || stage.Trigger.Trim().Length > 200) ||
            (timing == ContractPaymentTiming.BeforeDelivery && stages.Any(stage => stage.Timing != timing)) ||
            (timing == ContractPaymentTiming.AfterAcceptance && stages.Any(stage => stage.Timing != timing)) ||
            (timing == ContractPaymentTiming.Staged && (!stages.Any(stage => stage.Timing == ContractPaymentTiming.BeforeDelivery) ||
                !stages.Any(stage => stage.Timing == ContractPaymentTiming.AfterAcceptance))) ||
            timing is not (ContractPaymentTiming.BeforeDelivery or ContractPaymentTiming.AfterAcceptance or ContractPaymentTiming.Staged))
            throw new InvalidOperationException("Enter 1–20 stages matching the plan type, with triggers and explicit invoice requirements.");

        var fixedPlan = stages.Any(stage => stage.FixedAmount.HasValue);
        if (!fixedPlan)
        {
            if (stages.Sum(stage => stage.Percentage) != 100m || stages.Any(stage => stage.Percentage <= 0 ||
                    stage.Percentage > 100 || decimal.Round(stage.Percentage, 4) != stage.Percentage ||
                    stage.Currency != null || stage.Allocation != ContractStageAllocation.Unspecified))
                throw new InvalidOperationException("Percentage stages must total exactly 100%; do not mix fixed amounts or allocation modes.");
            return;
        }
        if (stages.Any(stage => !stage.FixedAmount.HasValue || stage.FixedAmount <= 0 || stage.Percentage != 0 ||
                stage.Currency != contract.Currency ||
                stage.Allocation is not (ContractStageAllocation.FullContractOrderOnly or ContractStageAllocation.ProportionalPartialOrders)) ||
            stages.Select(stage => stage.Allocation).Distinct().Count() != 1 ||
            stages.Select(stage => stage.Trigger.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != stages.Count ||
            stages.Sum(stage => stage.FixedAmount!.Value) != contract.ContractAmount)
            throw new InvalidOperationException("Fixed stages must total the contract amount in its currency, with unique triggers and one explicit partial-order allocation policy; do not mix percentages.");
        foreach (var stage in stages)
            await currencyService.ValidateAmountScaleAsync(contract.Currency, stage.FixedAmount!.Value,
                "Fixed contractual stage amount", cancellationToken: cancellationToken);
    }

    public async Task UpdateDraftPaymentPlanAsync(Guid contractId, long expectedVersion, ContractPaymentTiming timing,
        string terms, User actor, CancellationToken cancellationToken = default)
    {
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (!await PurchaseContractAccess.CanEditAsync(dbContext, contract, actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the creating project manager can edit or submit this contract.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("The purchase contract changed concurrently.");
        if (contract.Status != PurchaseContractStatus.Draft || contract.ConfirmationAssigneeId != null ||
            (contract.UsesDutyWorkflow && contract.DutyStage is not (ProcurementDutyStage.Draft or ProcurementDutyStage.Returned)) ||
            string.IsNullOrWhiteSpace(terms) || terms.Trim().Length > 1000 || timing == ContractPaymentTiming.Unspecified)
            throw new InvalidOperationException("Only an unsubmitted draft can have its original payment terms and plan type updated.");
        ValidatePaymentTiming(terms, timing);
        var before = new { contract.PaymentTiming, contract.PaymentTerms };
        if (contract.PaymentTiming != timing) contract.PaymentPlanJson = null;
        contract.PaymentTiming = timing;
        contract.PaymentTerms = terms.Trim();
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "DraftPaymentPlanUpdated", actor,
            before: before, after: new { contract.PaymentTiming, contract.PaymentTerms });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task SubmitContractConfirmationAsync(Guid contractId, long expectedVersion, User actor,
        CancellationToken cancellationToken = default, ContractPaymentTiming? timing = null,
        string? terms = null, IReadOnlyList<ContractPaymentPlanStage>? stages = null, string? procurementAssigneeId = null)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var contract = await dbContext.PurchaseContracts.Include(item => item.Project)
            .SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (!await PurchaseContractAccess.CanEditAsync(dbContext, contract, actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the creating project manager can edit or submit this contract.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("The purchase contract changed concurrently.");
        if (contract.Status != PurchaseContractStatus.Draft || contract.ConfirmationAssigneeId != null ||
            (contract.UsesDutyWorkflow && contract.DutyStage is not (ProcurementDutyStage.Draft or ProcurementDutyStage.Returned)))
            throw new InvalidOperationException("Only an unsubmitted draft can be submitted for procurement approval.");
        if (!contract.UsesDutyWorkflow)
        {
        if (string.IsNullOrWhiteSpace(procurementAssigneeId) || procurementAssigneeId == actor.Id ||
            procurementAssigneeId == contract.CreatedById || !await PurchaseContractAccess.Reviewers(dbContext)
                .AnyAsync(user => user.Id == procurementAssigneeId, cancellationToken))
            throw new InvalidOperationException("Select an independent procurement approver.");
        var approver = await dbContext.Users.SingleAsync(user => user.Id == procurementAssigneeId, cancellationToken);
        if (approver.LockoutEnabled && approver.LockoutEnd > DateTimeOffset.UtcNow)
            throw new InvalidOperationException("Select an independent procurement approver.");
        }
        var proposed = timing.HasValue ? new PurchaseContract {
            ContractNo = contract.ContractNo, Name = contract.Name,
            PaymentTiming = timing.Value, PaymentTerms = terms, ContractAmount = contract.ContractAmount,
            Currency = contract.Currency, PaymentPlanJson = System.Text.Json.JsonSerializer.Serialize(stages ?? [])
        } : contract;
        if (proposed.PaymentTiming == ContractPaymentTiming.Unspecified || string.IsNullOrWhiteSpace(proposed.PaymentTerms) ||
            proposed.PaymentTerms.Trim().Length > 1000)
            throw new InvalidOperationException("请填写合同付款条款原文并选择付款计划类型。");
        ValidatePaymentTiming(proposed.PaymentTerms, proposed.PaymentTiming);
        var proposedStages = System.Text.Json.JsonSerializer.Deserialize<List<ContractPaymentPlanStage>>(proposed.PaymentPlanJson ?? "[]") ?? [];
        if (proposed.PaymentTiming != ContractPaymentTiming.Staged &&
            (proposedStages.Count != 1 || proposedStages[0].Percentage != 100m || proposedStages[0].FixedAmount.HasValue))
            throw new InvalidOperationException("简单付款计划必须只有一个 100% 节点，请选择分期计划配置多个节点。");
        await ValidateStagesAsync(proposed, proposedStages, cancellationToken);
        var originals = await dbContext.AttachmentLinks.Where(link => link.OwnerType == AttachmentOwnerType.PurchaseContract &&
                link.OwnerId.ToLower() == contractId.ToString() && link.Category == AttachmentCategory.Contract &&
                link.RemovedAt == null && link.Attachment != null && link.Attachment.DeletedAt == null &&
                link.Attachment.StorageArea == AttachmentStorageArea.Vault && link.Attachment.Size > 0 &&
                link.Attachment.Sha256.Length == 64 && link.Attachment.ScanStatus != AttachmentScanStatus.Rejected)
            .Select(link => link.Attachment!).Distinct().ToListAsync(cancellationToken);
        if (originals.Count == 0) throw new InvalidOperationException("Attach the signed contract original before procurement approval.");
        foreach (var original in originals)
        {
          if (storageService != null)
          {
            var path = storageService.GetFilePhysicalPath(original.StoragePath, isVault: true);
            if (!File.Exists(path) || new FileInfo(path).Length != original.Size)
                throw new InvalidOperationException("The signed original is missing or changed.");
            await using var file = File.OpenRead(path);
            if (!string.Equals(Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file, cancellationToken)), original.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Signed original integrity check failed.");
        }
        }
        await projectFinanceService.ReserveContractAsync(contract, cancellationToken);
        var before = new { contract.PaymentTiming, contract.PaymentTerms, contract.PaymentPlanJson };
        if (timing.HasValue)
        {
            contract.PaymentTiming = proposed.PaymentTiming;
            contract.PaymentTerms = proposed.PaymentTerms!.Trim();
            contract.PaymentPlanJson = proposed.PaymentPlanJson;
            auditService.Append("PurchaseContract", contract.Id.ToString(), "DraftPaymentPlanUpdated", actor,
                before: before, after: new { contract.PaymentTiming, contract.PaymentTerms, contract.PaymentPlanJson });
        }
        contract.RequiresOwnerConfirmation = true;
        contract.ConfirmationAssigneeId = contract.UsesDutyWorkflow ? null : procurementAssigneeId;
        if (contract.UsesDutyWorkflow)
        {
            contract.DutyStage = ProcurementDutyStage.Procurement;
            contract.ProcurementReviewedById = null;
            contract.FinanceReviewedById = null;
            contract.AccountsPayableOwnerId = null;
        }
        contract.ConfirmationSubmittedAt = DateTime.UtcNow;
        contract.ConfirmationReturnReason = null;
        contract.UpdateTime = DateTime.UtcNow;
        await AssignContractDutyAsync(contract, actor, cancellationToken);
        auditService.Append("PurchaseContract", contract.Id.ToString(), "SubmittedForProcurementApproval", actor,
            after: new { contract.ConfirmationAssigneeId, contract.ConfirmationSubmittedAt });
        outboxService.Enqueue("PurchaseContractProcurementApprovalRequested", new { contract.Id, contract.ConfirmationAssigneeId });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ConfirmContractAsync(Guid contractId, long expectedVersion, bool approve, string reason,
        User actor, CancellationToken cancellationToken = default)
    {
        if (await dbContext.PurchaseContracts.AnyAsync(c => c.Id == contractId && c.UsesDutyWorkflow, cancellationToken))
        {
            await ReviewDutyContractAsync(contractId, expectedVersion, approve, reason, actor, cancellationToken);
            return;
        }
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("The purchase contract changed concurrently.");
        if (contract.Status != PurchaseContractStatus.Draft || contract.ConfirmationAssigneeId != actor.Id ||
            contract.CreatedById == actor.Id || contract.ConfirmationSubmittedAt == null ||
            !await PurchaseContractAccess.Reviewers(dbContext).AnyAsync(user => user.Id == actor.Id, cancellationToken) ||
            await dbContext.Projects.AnyAsync(project => project.Id == contract.ProjectId && project.ManagerId == actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the assigned independent procurement approver can approve or return this contract.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new InvalidOperationException("Record the confirmation or return reason.");
        if (approve) await projectFinanceService.ReserveContractAsync(contract, cancellationToken);
        else await projectFinanceService.ReleaseContractAsync(contract, cancellationToken);
        contract.ConfirmationAssigneeId = null;
        contract.UpdateTime = DateTime.UtcNow;
        if (approve)
        {
            contract.OwnerConfirmedAt = DateTime.UtcNow;
            contract.OwnerConfirmedById = actor.Id;
            contract.Status = PurchaseContractStatus.Active;
        }
        else contract.ConfirmationReturnReason = reason.Trim();
        auditService.Append("PurchaseContract", contract.Id.ToString(), approve ? "ProcurementApproved" : "ReturnedByProcurement", actor,
            after: new { Reason = reason.Trim(), contract.OwnerConfirmedAt });
        outboxService.Enqueue(approve ? "PurchaseContractProcurementApproved" : "PurchaseContractReturned",
            new { contract.Id, RecipientId = contract.CreatedById, Reason = reason.Trim() });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ActivateContractAsync(Guid contractId, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("The purchase contract changed concurrently.");
        if (contract.Status != PurchaseContractStatus.Draft) throw new InvalidOperationException("Only draft purchase contracts can be activated.");
        if (contract.RequiresOwnerConfirmation && contract.OwnerConfirmedAt == null)
            throw new InvalidOperationException("Submit the signed original and payment plan to independent procurement approval first.");
        contract.Status = PurchaseContractStatus.Active;
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "Activated", actor);
        outboxService.Enqueue("PurchaseContractActivated", new { contract.Id, contract.ContractNo });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<PurchaseContract> AmendPaymentTermsAsync(
        Guid contractId, long expectedVersion, string newTerms, string reason, Guid attachmentId,
        User actor, CancellationToken cancellationToken = default, ContractPaymentTiming? paymentTiming = null)
    {
        if (paymentTiming.HasValue && !Enum.IsDefined(paymentTiming.Value))
            throw new InvalidOperationException("Select a valid structured payment timing.");
        if (actor == null || string.IsNullOrWhiteSpace(actor.Id))
            throw new InvalidOperationException("An amendment actor is required.");
        var normalizedTerms = newTerms?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedTerms) || normalizedTerms.Length > 1000 ||
            normalizedTerms.Contains("不得付款", StringComparison.Ordinal))
            throw new InvalidOperationException("Enter valid payment terms; '不得付款' is not an amendable payment term.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new InvalidOperationException("A correction reason (up to 1000 characters) is required.");

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken) : null;
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (contract.Version != expectedVersion)
            throw new DbUpdateConcurrencyException("The purchase contract changed concurrently. Refresh and try again.");
        if (contract.Status != PurchaseContractStatus.Active)
            throw new InvalidOperationException("Only active purchase contracts can have their payment terms corrected.");
        if (contract.RequiresOwnerConfirmation)
            throw new InvalidOperationException("An owner-confirmed payment plan cannot be changed through the legacy correction action; preserve the signed plan and use a reviewed legal amendment.");
        if (await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == contractId, cancellationToken) ||
            await dbContext.PurchaseContractPaymentMilestones.AnyAsync(item => item.PurchaseContractId == contractId, cancellationToken) ||
            await dbContext.SupplierPrepayments.AnyAsync(item => item.Milestone != null && item.Milestone.PurchaseContractId == contractId, cancellationToken))
            throw new InvalidOperationException("Payment terms cannot be corrected after a purchase order or prepayment milestone/request is linked.");

        var evidence = await dbContext.AttachmentLinks
            .Where(link => link.AttachmentId == attachmentId && link.OwnerType == AttachmentOwnerType.PurchaseContract &&
                link.Category == AttachmentCategory.Contract && link.RemovedAt == null &&
                link.OwnerId.ToLower() == contractId.ToString().ToLower())
            .Select(link => link.Attachment)
            .FirstOrDefaultAsync(cancellationToken);
        if (evidence == null || evidence.DeletedAt != null || evidence.StorageArea != AttachmentStorageArea.Vault ||
            evidence.ScanStatus == AttachmentScanStatus.Rejected || evidence.Size <= 0 ||
            string.IsNullOrWhiteSpace(evidence.StoragePath) ||
            evidence.Sha256.Length != 64 || !evidence.Sha256.All(Uri.IsHexDigit))
            throw new InvalidOperationException("SIGNED_CONTRACT_ATTACHMENT_REQUIRED: Link a nonrejected Vault attachment categorized as Contract to this purchase contract, with a positive size and valid SHA-256 hash. General attachments do not qualify.");

        var oldTerms = contract.PaymentTerms;
        var oldTiming = contract.PaymentTiming;
        ValidatePaymentTiming(normalizedTerms, paymentTiming ?? oldTiming);
        if (string.Equals(oldTerms, normalizedTerms, StringComparison.Ordinal) &&
            (!paymentTiming.HasValue || paymentTiming.Value == contract.PaymentTiming))
            throw new InvalidOperationException("New payment terms or structured timing must differ from the existing terms.");
        if (dbContext.Database.IsRelational())
        {
            var updated = await dbContext.PurchaseContracts.Where(item => item.Id == contractId &&
                    item.Version == expectedVersion && item.Status == PurchaseContractStatus.Active)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, expectedVersion + 1), cancellationToken);
            if (updated != 1)
                throw new DbUpdateConcurrencyException("The purchase contract changed concurrently. Refresh and try again.");
            Synchronize(dbContext.Entry(contract).Property(item => item.Version), expectedVersion + 1);
        }
        var amendedAt = DateTime.UtcNow;
        contract.PaymentTerms = normalizedTerms;
        if (paymentTiming.HasValue) contract.PaymentTiming = paymentTiming.Value;
        contract.UpdateTime = amendedAt;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "PaymentTermsAmended", actor,
            before: new { contract.ContractNo, PaymentTerms = oldTerms, PaymentTiming = oldTiming },
            after: new { contract.ContractNo, PaymentTerms = normalizedTerms, contract.PaymentTiming },
            metadata: new { Reason = reason.Trim(), AttachmentId = attachmentId, AmendedAtUtc = amendedAt });
        outboxService.Enqueue("PurchaseContractPaymentTermsAmended", new
        {
            contract.Id, contract.ContractNo, AttachmentId = attachmentId, ActorId = actor.Id,
            Reason = reason.Trim(), AmendedAtUtc = amendedAt, OldTerms = oldTerms, NewTerms = normalizedTerms,
            OldTiming = oldTiming, NewTiming = contract.PaymentTiming
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return contract;
    }

    public async Task<PurchaseContract> ClassifyActiveContractPaymentTimingAsync(
        Guid contractId, long expectedVersion, ContractPaymentTiming timing, string reason,
        Guid signedContractAttachmentId, User actor, CancellationToken cancellationToken = default)
    {
        if (timing is not (ContractPaymentTiming.BeforeDelivery or ContractPaymentTiming.AfterAcceptance or ContractPaymentTiming.Staged))
            throw new InvalidOperationException("Choose a supported payment and delivery sequence.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            throw new InvalidOperationException("Explain why this contract timing is being classified.");
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken) : null;
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("Contract changed; reload before classifying.");
        if (contract.Status != PurchaseContractStatus.Active || contract.PaymentTiming != ContractPaymentTiming.Unspecified)
            throw new InvalidOperationException("Only an active unclassified contract can have its payment timing classified.");
        if (string.IsNullOrWhiteSpace(contract.PaymentTerms))
            throw new InvalidOperationException("Review recorded signed payment terms before classifying timing.");
        ValidatePaymentTiming(contract.PaymentTerms, timing);
        if (await dbContext.PurchaseContractPaymentMilestones.AnyAsync(item => item.PurchaseContractId == contractId, cancellationToken) ||
            await dbContext.SupplierPrepayments.AnyAsync(item => item.Milestone != null && item.Milestone.PurchaseContractId == contractId, cancellationToken) ||
            await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == contractId &&
                item.BusinessStatus != PurchaseOrderBusinessStatus.Draft &&
                item.BusinessStatus != PurchaseOrderBusinessStatus.Returned &&
                item.BusinessStatus != PurchaseOrderBusinessStatus.ProjectApproval &&
                item.BusinessStatus != PurchaseOrderBusinessStatus.ProcurementReview &&
                item.BusinessStatus != PurchaseOrderBusinessStatus.FinanceReview, cancellationToken))
            throw new InvalidOperationException("Contract timing cannot be classified after payment milestones or approved orders exist.");
        var evidence = await dbContext.AttachmentLinks.Where(link => link.AttachmentId == signedContractAttachmentId &&
                link.OwnerType == AttachmentOwnerType.PurchaseContract && link.Category == AttachmentCategory.Contract &&
                link.RemovedAt == null && link.OwnerId.ToLower() == contractId.ToString())
            .Select(link => link.Attachment).FirstOrDefaultAsync(cancellationToken);
        if (evidence == null || evidence.DeletedAt != null || evidence.StorageArea != AttachmentStorageArea.Vault ||
            evidence.ScanStatus == AttachmentScanStatus.Rejected || evidence.Size <= 0 ||
            evidence.Sha256.Length != 64 || !evidence.Sha256.All(Uri.IsHexDigit))
            throw new InvalidOperationException("SIGNED_CONTRACT_ATTACHMENT_REQUIRED: Verify the linked signed contract original before classifying payment timing.");
        if (dbContext.Database.IsRelational())
        {
            var updated = await dbContext.PurchaseContracts.Where(item => item.Id == contractId && item.Version == expectedVersion &&
                    item.Status == PurchaseContractStatus.Active && item.PaymentTiming == ContractPaymentTiming.Unspecified)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, expectedVersion + 1), cancellationToken);
            if (updated != 1) throw new DbUpdateConcurrencyException("Contract payment timing changed concurrently.");
            Synchronize(dbContext.Entry(contract).Property(item => item.Version), expectedVersion + 1);
        }
        contract.PaymentTiming = timing;
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "PaymentTimingClassified", actor,
            before: new { PaymentTiming = ContractPaymentTiming.Unspecified, contract.PaymentTerms },
            after: new { contract.PaymentTiming, contract.PaymentTerms },
            metadata: new { Reason = reason.Trim(), AttachmentId = signedContractAttachmentId });
        outboxService.Enqueue("PurchaseContractPaymentTimingClassified", new
        {
            contract.Id, contract.ContractNo, contract.PaymentTiming, ActorId = actor.Id,
            AttachmentId = signedContractAttachmentId, Reason = reason.Trim()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return contract;
    }

    public async Task<PurchaseOrder> CreateOrderDraftAsync(
        int buyerCompanyEntityId,
        int supplierId,
        Guid? purchaseContractId,
        string currency,
        string? purpose,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var normalizedCurrency = await currencyService.RequireActiveAsync(currency, cancellationToken);
        if (!await dbContext.CompanyEntities.AnyAsync(item => item.Id == buyerCompanyEntityId &&
                item.IsActive && item.CanOwnProjects, cancellationToken))
            throw new InvalidOperationException("Select an active buyer with the owning company role.");
        if (!await dbContext.Suppliers.AnyAsync(item => item.Id == supplierId && item.IsActive, cancellationToken))
            throw new InvalidOperationException("Select an active supplier.");
        if (purchaseContractId.HasValue)
        {
            var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == purchaseContractId, cancellationToken)
                ?? throw new InvalidOperationException("Select an existing purchase contract.");
            if (contract.Status != PurchaseContractStatus.Active || contract.SupplierId != supplierId ||
                contract.BuyerCompanyEntityId != buyerCompanyEntityId || contract.Currency != normalizedCurrency)
                throw new InvalidOperationException("Purchase order supplier, company, and currency must match the active contract.");
            if (!await CanUseProjectAsync(contract.ProjectId, actor.Id, cancellationToken))
                throw new UnauthorizedAccessException("You cannot use the purchase contract project.");
            await TouchContractFinancialVersionAsync(contract, cancellationToken);
        }
        var order = new PurchaseOrder
        {
            OrderNo = await sequenceService.NextPurchaseOrderNoAsync(cancellationToken),
            PurchaseContractId = purchaseContractId,
            BuyerCompanyEntityId = buyerCompanyEntityId,
            SupplierId = supplierId,
            Currency = normalizedCurrency,
            Purpose = purpose?.Trim(),
            RequestedById = actor.Id,
            RequestedByDisplayName = actor.DisplayName
        };
        dbContext.PurchaseOrders.Add(order);
        auditService.Append("PurchaseOrder", order.Id.ToString(), "DraftCreated", actor, after: new { order.OrderNo, buyerCompanyEntityId, supplierId, purchaseContractId });
        outboxService.Enqueue("PurchaseOrderDraftCreated", new { order.Id, order.OrderNo });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return order;
    }

    public async Task<PurchaseOrderLine> AddOrderLineAsync(
        Guid orderId,
        string description,
        string? specification,
        decimal quantity,
        decimal unitPrice,
        bool createsAsset,
        IReadOnlyDictionary<int, decimal> allocations,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var order = await EditableOrderAsync(orderId, actor.Id, cancellationToken);
        if (quantity <= 0 || unitPrice <= 0) throw new InvalidOperationException("Quantity and unit price must be greater than zero.");
        await currencyService.ValidateAmountScaleAsync(order.Currency, unitPrice, "Unit price", cancellationToken: cancellationToken);
        var grossAmount = decimal.Round(quantity * unitPrice, 4, MidpointRounding.AwayFromZero);
        await currencyService.ValidateAmountScaleAsync(order.Currency, grossAmount, "Line gross amount", cancellationToken: cancellationToken);
        foreach (var allocation in allocations)
            await currencyService.ValidateAmountScaleAsync(order.Currency, allocation.Value, "Line allocation", cancellationToken: cancellationToken);
        if (allocations.Count == 0 || allocations.Values.Any(amount => amount <= 0) || allocations.Values.Sum() != grossAmount)
            throw new InvalidOperationException("Line project allocations must equal the line gross amount.");
        var contractProjectId = order.PurchaseContractId.HasValue
            ? await dbContext.PurchaseContracts.Where(item => item.Id == order.PurchaseContractId).Select(item => (int?)item.ProjectId).SingleAsync(cancellationToken)
            : null;
        var costObjectIds = order.Lines.SelectMany(line => line.Allocations).Select(allocation => allocation.CostObjectId)
            .Concat(allocations.Keys).Distinct().ToArray();
        var costObjects = await dbContext.CostObjects.Include(item => item.Project)
            .Where(item => costObjectIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, cancellationToken);
        if (costObjects.Count != costObjectIds.Length)
            throw new InvalidOperationException("Select active project cost objects.");
        foreach (var allocation in allocations)
        {
            var costObject = costObjects[allocation.Key];
            var project = costObject.Project ?? throw new InvalidOperationException("Cost object is not linked to a project.");
            if (!costObject.IsActive || project.Status != ProjectStatus.Active || project.OwningCompanyEntityId != order.BuyerCompanyEntityId || costObject.Currency != order.Currency)
                throw new InvalidOperationException("All purchase allocations must use active projects of the buyer company and order currency.");
            if (contractProjectId.HasValue && project.Id != contractProjectId.Value)
                throw new InvalidOperationException("A contract-backed order can only allocate to the contract project.");
            if (!await CanUseProjectAsync(project.Id, actor.Id, cancellationToken))
                throw new UnauthorizedAccessException("You can only use projects you participate in.");
        }
        var plannedAmounts = order.Lines.SelectMany(line => line.Allocations)
            .Select(allocation => (allocation.CostObjectId, allocation.Amount))
            .Concat(allocations.Select(allocation => (CostObjectId: allocation.Key, Amount: allocation.Value)));
        foreach (var projectGroup in plannedAmounts.GroupBy(item => costObjects[item.CostObjectId].ProjectId!.Value).OrderBy(group => group.Key))
        {
            var project = costObjects[projectGroup.First().CostObjectId].Project!;
            var summary = await projectFinanceService.GetBudgetSummaryAsync(project.Id, cancellationToken);
            var arrangementCredit = await projectFinanceService.GetPurchaseOrderArrangementCreditAsync(order.PurchaseContractId, project.Id, cancellationToken);
            if (summary.Controlled && projectGroup.Sum(item => item.Amount) > summary.Available + arrangementCredit)
                throw new InvalidOperationException($"Project {project.Code} budget is insufficient.");
        }
        var line = new PurchaseOrderLine
        {
            Sequence = (order.Lines.Count == 0 ? 0 : order.Lines.Max(item => item.Sequence)) + 1,
            Description = description.Trim(),
            Specification = specification?.Trim(),
            Quantity = quantity,
            UnitPrice = unitPrice,
            GrossAmount = grossAmount,
            CreatesAsset = true
        };
        foreach (var allocation in allocations)
            line.Allocations.Add(new PurchaseOrderAllocation { CostObjectId = allocation.Key, Amount = allocation.Value });
        order.Lines.Add(line);
        order.TotalAmount = order.Lines.Sum(item => item.GrossAmount);
        order.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseOrder", order.Id.ToString(), "LineAdded", actor, metadata: new { line.Sequence, line.GrossAmount, AssetReviewRequired = true, RequestedAssetFlag = createsAsset });
        await dbContext.SaveChangesAsync(cancellationToken);
        return line;
    }

    public async Task DeleteUnsubmittedOrderDraftAsync(
        Guid orderId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var order = await dbContext.PurchaseOrders
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.Id == orderId &&
                item.RequestedById == actor.Id &&
                item.BusinessStatus == PurchaseOrderBusinessStatus.Draft &&
                item.ApprovalStatus == PurchaseOrderApprovalStatus.NotStarted &&
                !item.ApprovalTasks.Any() &&
                !item.Acceptances.Any(), cancellationToken)
            ?? throw new KeyNotFoundException("Unsubmitted purchase order draft not found.");
        var attachmentLinks = await dbContext.AttachmentLinks
            .Where(link => link.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                link.OwnerId == order.Id.ToString() && link.RemovedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var link in attachmentLinks)
            link.RemovedAt = DateTime.UtcNow;
        auditService.Append("PurchaseOrder", order.Id.ToString(), "DraftDeleted", actor,
            before: new { order.OrderNo, order.TotalAmount, LineCount = order.Lines.Count, AttachmentCount = attachmentLinks.Count });
        outboxService.Enqueue("PurchaseOrderDraftDeleted", new { order.Id, order.OrderNo }, order.Id.ToString());
        dbContext.PurchaseOrders.Remove(order);
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task DeleteOrderLineAsync(
        Guid orderId,
        long lineId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var order = await EditableOrderAsync(orderId, actor.Id, cancellationToken);
        var line = order.Lines.SingleOrDefault(item => item.Id == lineId)
            ?? throw new KeyNotFoundException("Purchase order line not found.");
        dbContext.PurchaseOrderLines.Remove(line);
        order.TotalAmount -= line.GrossAmount;
        order.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseOrder", order.Id.ToString(), "LineDeleted", actor, metadata: new { line.Id, line.Sequence, line.GrossAmount });
        outboxService.Enqueue("PurchaseOrderLineDeleted", new { order.Id, LineId = line.Id });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task SubmitOrderAsync(Guid orderId, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var order = await dbContext.PurchaseOrders
            .Include(item => item.PurchaseContract)
            .Include(item => item.Lines).ThenInclude(line => line.Allocations).ThenInclude(allocation => allocation.CostObject)!.ThenInclude(costObject => costObject!.Project)
            .Include(item => item.ApprovalTasks)
            .SingleOrDefaultAsync(item => item.Id == orderId && item.RequestedById == actor.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase order not found.");
        if (order.Version != expectedVersion) throw new DbUpdateConcurrencyException("The purchase order changed concurrently.");
        if (order.BusinessStatus is not (PurchaseOrderBusinessStatus.Draft or PurchaseOrderBusinessStatus.Returned))
            throw new InvalidOperationException("Only draft or returned orders can be submitted.");
        if (order.Lines.Count == 0 || order.TotalAmount <= 0 || order.Lines.Sum(line => line.GrossAmount) != order.TotalAmount)
            throw new InvalidOperationException("Add valid purchase order lines before submitting.");
        foreach (var line in order.Lines)
        {
            if (line.Allocations.Count == 0 || line.Allocations.Sum(allocation => allocation.Amount) != line.GrossAmount)
                throw new InvalidOperationException($"Purchase order line {line.Sequence} allocations must equal its amount.");
            foreach (var allocation in line.Allocations)
            {
                var project = allocation.CostObject?.Project ?? throw new InvalidOperationException("Purchase allocation project no longer exists.");
                if (project.Status != ProjectStatus.Active || project.OwningCompanyEntityId != order.BuyerCompanyEntityId ||
                    allocation.CostObject!.Currency != order.Currency)
                    throw new InvalidOperationException("Purchase allocation project, company, or currency changed after draft creation.");
                if (order.PurchaseContract != null && project.Id != order.PurchaseContract.ProjectId)
                    throw new InvalidOperationException("Contract-backed order allocation no longer matches the contract project.");
            }
        }
        await projectFinanceService.ValidatePurchaseOrderBudgetAvailabilityAsync(order, cancellationToken);
        if (order.PurchaseContract != null)
        {
            if (order.PurchaseContract.Status != PurchaseContractStatus.Active)
                throw new InvalidOperationException("The linked purchase contract is not active.");
            if (order.Currency != order.PurchaseContract.Currency || order.SupplierId != order.PurchaseContract.SupplierId ||
                order.BuyerCompanyEntityId != order.PurchaseContract.BuyerCompanyEntityId)
                throw new InvalidOperationException("The order currency, supplier and buyer must match its contract.");
            await TouchContractFinancialVersionAsync(order.PurchaseContract, cancellationToken);
            var reserved = await dbContext.PurchaseOrders.Where(item =>
                    item.PurchaseContractId == order.PurchaseContractId && item.Id != order.Id &&
                    item.BusinessStatus != PurchaseOrderBusinessStatus.Draft &&
                    item.BusinessStatus != PurchaseOrderBusinessStatus.Returned &&
                    item.BusinessStatus != PurchaseOrderBusinessStatus.Rejected &&
                    item.BusinessStatus != PurchaseOrderBusinessStatus.Cancelled)
                .SumAsync(item => item.TotalAmount, cancellationToken);
            if (reserved + order.TotalAmount > order.PurchaseContract.ContractAmount)
                throw new InvalidOperationException("Purchase order exceeds the remaining contract amount.");
            if (order.PurchaseContract.RequiresOwnerConfirmation)
            {
                if (order.PurchaseContract.OwnerConfirmedAt == null || string.IsNullOrWhiteSpace(order.PurchaseContract.PaymentPlanJson))
                    throw new InvalidOperationException("The contract owner must confirm its structured payment plan before order submission.");
                var stages = System.Text.Json.JsonSerializer.Deserialize<List<ContractPaymentPlanStage>>(order.PurchaseContract.PaymentPlanJson) ?? [];
                await ValidateStagesAsync(order.PurchaseContract, stages, cancellationToken);
                var existing = await dbContext.PurchaseContractPaymentMilestones.Where(item => item.PurchaseOrderId == order.Id)
                    .ToListAsync(cancellationToken);
                if (existing.Count > 0 && await dbContext.SupplierPrepayments.AnyAsync(item => item.Milestone!.PurchaseOrderId == order.Id, cancellationToken))
                    throw new InvalidOperationException("An order with payment requests cannot regenerate its payment plan.");
                if (stages[0].FixedAmount.HasValue && stages[0].Allocation == ContractStageAllocation.FullContractOrderOnly &&
                    (reserved != 0 || order.TotalAmount != order.PurchaseContract.ContractAmount))
                    throw new InvalidOperationException("This fixed plan requires a single full-contract order; partial orders are not authorized.");
                var otherMilestones = await dbContext.PurchaseContractPaymentMilestones.Where(item =>
                    item.PurchaseContractId == order.PurchaseContractId && item.PurchaseOrderId != order.Id &&
                    item.PurchaseOrder!.BusinessStatus != PurchaseOrderBusinessStatus.Draft &&
                    item.PurchaseOrder.BusinessStatus != PurchaseOrderBusinessStatus.Returned &&
                    item.PurchaseOrder.BusinessStatus != PurchaseOrderBusinessStatus.Rejected &&
                    item.PurchaseOrder.BusinessStatus != PurchaseOrderBusinessStatus.Cancelled).ToListAsync(cancellationToken);
                var scale = await dbContext.CurrencyDefinitions.Where(item => item.Code == order.Currency)
                    .Select(item => item.DecimalPlaces).SingleAsync(cancellationToken);
                decimal assigned = 0;
                var generated = new List<PurchaseContractPaymentMilestone>();
                for (var index = 0; index < stages.Count; index++)
                {
                    var stage = stages[index];
                    var previouslyAllocated = otherMilestones.Where(item => item.Trigger == stage.Trigger.Trim()).Sum(item => item.Amount);
                    // Fixed stages allocate cumulative contractual money, not a silently converted percentage.
                    var amount = index == stages.Count - 1 ? order.TotalAmount - assigned : stage.FixedAmount.HasValue
                        ? decimal.Round(stage.FixedAmount.Value * (reserved + order.TotalAmount) / order.PurchaseContract.ContractAmount,
                            scale, MidpointRounding.AwayFromZero) - previouslyAllocated
                        : decimal.Round(order.TotalAmount * stage.Percentage / 100m, scale, MidpointRounding.AwayFromZero);
                    if (amount <= 0 || (stage.FixedAmount.HasValue && previouslyAllocated + amount > stage.FixedAmount.Value))
                        throw new InvalidOperationException("The order is too small or its rounded allocation exceeds a fixed contractual stage; adjust order amounts.");
                    assigned += amount;
                    generated.Add(new PurchaseContractPaymentMilestone
                    {
                        PurchaseContractId = order.PurchaseContract.Id, PurchaseOrderId = order.Id, Amount = amount,
                        Trigger = stage.Trigger.Trim(), PaymentTiming = stage.Timing,
                        RequiresInvoiceBeforePayment = stage.RequiresInvoiceBeforePayment, InvoiceRequirementConfirmed = true
                    });
                }
                dbContext.PurchaseContractPaymentMilestones.RemoveRange(existing);
                dbContext.PurchaseContractPaymentMilestones.AddRange(generated);
            }
        }
        var projects = order.Lines.SelectMany(line => line.Allocations).Select(allocation => allocation.CostObject!.Project!)
            .DistinctBy(project => project.Id).OrderBy(project => project.Id).ToList();
        var attempt = (order.ApprovalTasks.Count == 0 ? 0 : order.ApprovalTasks.Max(task => task.Attempt)) + 1;
        foreach (var old in order.ApprovalTasks.Where(task => task.Status is PurchaseOrderApprovalTaskStatus.Pending or PurchaseOrderApprovalTaskStatus.Waiting))
            old.Status = PurchaseOrderApprovalTaskStatus.Cancelled;
        foreach (var project in projects)
        {
            if (!await CanUseProjectAsync(project.Id, actor.Id, cancellationToken))
                throw new UnauthorizedAccessException("You no longer participate in one of the purchase projects.");
            if (project.ManagerId == actor.Id) continue;
            if (string.IsNullOrWhiteSpace(project.ManagerId))
                throw new InvalidOperationException($"Project {project.Code} requires a project manager.");
            order.ApprovalTasks.Add(new PurchaseOrderApprovalTask
            {
                Attempt = attempt,
                StepType = PurchaseOrderApprovalStepType.ProjectManager,
                Sequence = 1,
                ProjectId = project.Id,
                AssigneeUserId = project.ManagerId,
                AssigneeDisplayName = project.Manager?.DisplayName,
                Status = PurchaseOrderApprovalTaskStatus.Pending
            });
        }
        var needsProjectManagerApproval = order.ApprovalTasks.Any(task =>
            task.Attempt == attempt && task.StepType == PurchaseOrderApprovalStepType.ProjectManager);
        order.ApprovalTasks.Add(new PurchaseOrderApprovalTask
        {
            Attempt = attempt,
            StepType = PurchaseOrderApprovalStepType.Procurement,
            Sequence = 2,
            RequiredPermission = AppPermissionNames.CanExecuteProcurement,
            Status = needsProjectManagerApproval
                ? PurchaseOrderApprovalTaskStatus.Waiting
                : PurchaseOrderApprovalTaskStatus.Pending
        });
        order.ApprovalTasks.Add(new PurchaseOrderApprovalTask
        {
            Attempt = attempt,
            StepType = PurchaseOrderApprovalStepType.Finance,
            Sequence = 3,
            RequiredPermission = AppPermissionNames.CanApprovePurchaseOrders,
            Status = PurchaseOrderApprovalTaskStatus.Waiting
        });
        order.BusinessStatus = needsProjectManagerApproval
            ? PurchaseOrderBusinessStatus.ProjectApproval
            : PurchaseOrderBusinessStatus.ProcurementReview;
        order.ApprovalStatus = PurchaseOrderApprovalStatus.Pending;
        order.SubmittedAt = DateTime.UtcNow;
        order.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseOrder", order.Id.ToString(), "Submitted", actor);
        outboxService.Enqueue("PurchaseOrderSubmitted", new { order.Id, order.OrderNo, order.TotalAmount });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ActOnOrderAsync(
        long taskId,
        PurchaseOrderApprovalTaskStatus action,
        string comment,
        User actor,
        bool canApproveFinance,
        bool permanentRejectConfirmed = false,
        bool canExecuteProcurement = false,
        CancellationToken cancellationToken = default)
    {
        if (action is not (PurchaseOrderApprovalTaskStatus.Approved or PurchaseOrderApprovalTaskStatus.Returned or PurchaseOrderApprovalTaskStatus.Rejected))
            throw new InvalidOperationException("Invalid purchase order approval action.");
        if (action == PurchaseOrderApprovalTaskStatus.Rejected && !permanentRejectConfirmed)
            throw new InvalidOperationException("Permanent rejection must be explicitly confirmed.");
        if (action != PurchaseOrderApprovalTaskStatus.Rejected && permanentRejectConfirmed)
            throw new InvalidOperationException("Permanent rejection confirmation is only valid for a rejected action.");
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var task = await dbContext.PurchaseOrderApprovalTasks
            .Include(item => item.PurchaseOrder)!.ThenInclude(order => order!.ApprovalTasks)
            .Include(item => item.PurchaseOrder)!.ThenInclude(order => order!.Lines).ThenInclude(line => line.Allocations)
            .SingleOrDefaultAsync(item => item.Id == taskId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase order approval task not found.");
        var order = task.PurchaseOrder!;
        if (task.Status != PurchaseOrderApprovalTaskStatus.Pending) throw new InvalidOperationException("Only pending tasks can be processed.");
        if (task.StepType == PurchaseOrderApprovalStepType.ProjectManager && task.AssigneeUserId != actor.Id)
            throw new UnauthorizedAccessException("This task belongs to another approver.");
        if (task.StepType == PurchaseOrderApprovalStepType.Procurement && !canExecuteProcurement)
            throw new UnauthorizedAccessException("Purchase execution permission is required.");
        if (task.StepType == PurchaseOrderApprovalStepType.Finance && !canApproveFinance)
            throw new UnauthorizedAccessException("Purchase order finance approval is required.");
        if (order.RequestedById == actor.Id) throw new InvalidOperationException("You cannot approve your own purchase order.");
        if (task.StepType == PurchaseOrderApprovalStepType.Finance && action == PurchaseOrderApprovalTaskStatus.Approved)
        {
            await ValidateContractPaymentMilestonesAsync(order, cancellationToken);
            try
            {
                await projectFinanceService.ValidatePurchaseOrderBudgetAvailabilityAsync(order, cancellationToken);
            }
            catch (InvalidOperationException exception) when (exception.Message.EndsWith("budget is insufficient.", StringComparison.Ordinal))
            {
                task.Status = PurchaseOrderApprovalTaskStatus.Returned;
                task.ActedById = actor.Id;
                task.ActedByDisplayName = actor.DisplayName;
                task.Comment = "BudgetInsufficient";
                task.ActedAt = DateTime.UtcNow;
                foreach (var other in order.ApprovalTasks.Where(item => item.Id != task.Id && item.Status is PurchaseOrderApprovalTaskStatus.Pending or PurchaseOrderApprovalTaskStatus.Waiting))
                    other.Status = PurchaseOrderApprovalTaskStatus.Cancelled;
                order.BusinessStatus = PurchaseOrderBusinessStatus.Returned;
                order.ApprovalStatus = PurchaseOrderApprovalStatus.Returned;
                order.UpdateTime = DateTime.UtcNow;
                auditService.Append("PurchaseOrder", order.Id.ToString(), "ReturnedForInsufficientBudget", actor, metadata: new { task.Id, task.StepType, Reason = exception.Message });
                outboxService.Enqueue("PurchaseOrderReturnedForInsufficientBudget", new { order.Id, order.OrderNo, RequestedById = order.RequestedById, Reason = exception.Message });
                await dbContext.SaveChangesAsync(cancellationToken);
                if (transaction != null) await transaction.CommitAsync(cancellationToken);
                throw;
            }
        }
        task.Status = action;
        task.ActedById = actor.Id;
        task.ActedByDisplayName = actor.DisplayName;
        task.Comment = comment.Trim();
        task.ActedAt = DateTime.UtcNow;
        if (action is PurchaseOrderApprovalTaskStatus.Returned or PurchaseOrderApprovalTaskStatus.Rejected)
        {
            foreach (var other in order.ApprovalTasks.Where(item => item.Id != task.Id && item.Status is PurchaseOrderApprovalTaskStatus.Pending or PurchaseOrderApprovalTaskStatus.Waiting))
                other.Status = PurchaseOrderApprovalTaskStatus.Cancelled;
            order.BusinessStatus = action == PurchaseOrderApprovalTaskStatus.Returned ? PurchaseOrderBusinessStatus.Returned : PurchaseOrderBusinessStatus.Rejected;
            order.ApprovalStatus = action == PurchaseOrderApprovalTaskStatus.Returned ? PurchaseOrderApprovalStatus.Returned : PurchaseOrderApprovalStatus.Rejected;
            if (task.StepType == PurchaseOrderApprovalStepType.Finance)
                await projectFinanceService.ReleasePurchaseOrderAsync(order.Id, actor, cancellationToken);
        }
        else if (task.StepType == PurchaseOrderApprovalStepType.ProjectManager &&
                 order.ApprovalTasks.Where(item => item.Attempt == task.Attempt && item.StepType == PurchaseOrderApprovalStepType.ProjectManager)
                     .All(item => item.Id == task.Id || item.Status == PurchaseOrderApprovalTaskStatus.Approved))
        {
            order.ApprovalTasks.Single(item => item.Attempt == task.Attempt && item.StepType == PurchaseOrderApprovalStepType.Procurement).Status = PurchaseOrderApprovalTaskStatus.Pending;
            order.BusinessStatus = PurchaseOrderBusinessStatus.ProcurementReview;
        }
        else if (task.StepType == PurchaseOrderApprovalStepType.Procurement)
        {
            order.ApprovalTasks.Single(item => item.Attempt == task.Attempt && item.StepType == PurchaseOrderApprovalStepType.Finance).Status = PurchaseOrderApprovalTaskStatus.Pending;
            order.BusinessStatus = PurchaseOrderBusinessStatus.FinanceReview;
        }
        else if (task.StepType == PurchaseOrderApprovalStepType.Finance)
        {
            await projectFinanceService.CommitPurchaseOrderAsync(order, actor, cancellationToken);
            order.BusinessStatus = PurchaseOrderBusinessStatus.Approved;
            order.ApprovalStatus = PurchaseOrderApprovalStatus.Approved;
            order.ApprovedAt = DateTime.UtcNow;
        }
        order.UpdateTime = DateTime.UtcNow;
        auditService.Append("PurchaseOrder", order.Id.ToString(), $"Task{action}", actor, metadata: new { task.Id, task.StepType });
        outboxService.Enqueue("PurchaseOrderTaskActed", new { order.Id, TaskId = task.Id, Action = action.ToString() });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<DeliveryAcceptance> CreateDeliveryAcceptanceDraftAsync(
        Guid orderId,
        IReadOnlyDictionary<long, decimal> receivedLineQuantities,
        DateTime receivedAt,
        DateTime dueDate,
        string? note,
        User actor,
        CancellationToken cancellationToken = default,
        bool validateSubmitter = true)
    {
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var acceptance = await PrepareDeliveryAcceptanceAsync(orderId, receivedLineQuantities, receivedAt, dueDate, note, actor, validateSubmitter, cancellationToken);
        auditService.Append("DeliveryAcceptance", acceptance.Id.ToString(), "PhysicalReceiptDraftCreated", actor, after: new { acceptance.AcceptanceNo, OrderId = orderId });
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return acceptance;
        }
        catch (DbUpdateException exception)
        {
            throw new InvalidOperationException("Delivery acceptance application is already in progress for this purchase order line.", exception);
        }
    }

    public async Task<DeliveryAcceptance> SubmitDeliveryAcceptanceApplicationAsync(
        Guid orderId,
        IReadOnlyDictionary<long, decimal> receivedLineQuantities,
        DateTime receivedAt,
        string? note,
        bool isCompleteReceiptDeclared,
        string receiptPhotoStoragePath,
        string deliveryNoteStoragePath,
        User actor,
        AttachmentAccessContext attachmentAccess,
        CancellationToken cancellationToken = default)
    {
        if (attachmentService == null || storageService == null)
            throw new InvalidOperationException("Delivery acceptance evidence registration is unavailable.");

        var photoFileName = await ValidateDeliveryEvidenceAsync(receiptPhotoStoragePath, actor, isPhoto: true, cancellationToken);
        var noteFileName = await ValidateDeliveryEvidenceAsync(deliveryNoteStoragePath, actor, isPhoto: false, cancellationToken);
        if (string.Equals(receiptPhotoStoragePath.Replace('\\', '/'), deliveryNoteStoragePath.Replace('\\', '/'), StringComparison.Ordinal))
            throw new InvalidOperationException("The receipt photo and delivery note must be different files.");

        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        Guid? acceptanceId = null;
        try
        {
            var acceptance = await PrepareDeliveryAcceptanceAsync(orderId, receivedLineQuantities, receivedAt, receivedAt.AddDays(30), note, actor, true, cancellationToken);
            acceptanceId = acceptance.Id;
            await dbContext.SaveChangesAsync(cancellationToken);
            var isCompleteAfterThisBatch = await AllLinesPhysicallyConfirmedAsync(orderId, acceptance.Id, cancellationToken);
            if (isCompleteReceiptDeclared != isCompleteAfterThisBatch)
                throw new InvalidOperationException(isCompleteAfterThisBatch
                    ? "This batch completes every remaining ordered quantity. Select that all ordered goods are physically received."
                    : "This batch does not complete every remaining ordered quantity. Select that this is a partial receipt.");
            acceptance.IsCompleteReceiptDeclared = isCompleteReceiptDeclared;

            var photo = await RegisterOrReuseDeliveryEvidenceAsync(receiptPhotoStoragePath, photoFileName, PhotoContentType(photoFileName), actor, cancellationToken);
            await attachmentService.LinkAsync(photo.Id, AttachmentOwnerType.DeliveryAcceptance, acceptance.Id.ToString(), AttachmentCategory.Receipt, actor, attachmentAccess, cancellationToken);
            var noteAttachment = await RegisterOrReuseDeliveryEvidenceAsync(deliveryNoteStoragePath, noteFileName, "application/pdf", actor, cancellationToken);
            await attachmentService.LinkAsync(noteAttachment.Id, AttachmentOwnerType.DeliveryAcceptance, acceptance.Id.ToString(), AttachmentCategory.Delivery, actor, attachmentAccess, cancellationToken);
            await SubmitDeliveryAcceptanceAsync(acceptance.Id, actor, cancellationToken);

            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return acceptance;
        }
        catch (DbUpdateException exception)
        {
            throw new InvalidOperationException("Delivery acceptance application is already in progress for this purchase order line.", exception);
        }
        catch
        {
            if (transaction == null && acceptanceId.HasValue)
            {
                dbContext.ChangeTracker.Clear();
                var links = await dbContext.AttachmentLinks
                    .Where(link => link.OwnerType == AttachmentOwnerType.DeliveryAcceptance && link.OwnerId == acceptanceId.Value.ToString())
                    .ToListAsync(cancellationToken);
                dbContext.AttachmentLinks.RemoveRange(links);
                var claims = await dbContext.PurchaseOrderDeliveryClaims
                    .Where(claim => claim.HeldDeliveryAcceptanceId == acceptanceId.Value)
                    .ToListAsync(cancellationToken);
                dbContext.PurchaseOrderDeliveryClaims.RemoveRange(claims);
                var acceptance = await dbContext.DeliveryAcceptances.SingleOrDefaultAsync(item => item.Id == acceptanceId.Value, cancellationToken);
                if (acceptance != null) dbContext.DeliveryAcceptances.Remove(acceptance);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            dbContext.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task<Attachment> RegisterOrReuseDeliveryEvidenceAsync(
        string storagePath,
        string fileName,
        string contentType,
        User actor,
        CancellationToken cancellationToken)
    {
        var normalizedStoragePath = storagePath.Replace('\\', '/');
        var existing = await dbContext.Attachments.SingleOrDefaultAsync(attachment =>
            attachment.StorageArea == AttachmentStorageArea.Vault &&
            attachment.StoragePath == normalizedStoragePath &&
            attachment.UploadedById == actor.Id &&
            !attachment.DeletedAt.HasValue,
            cancellationToken);
        return existing ?? await attachmentService!.RegisterExistingAsync(
            normalizedStoragePath,
            AttachmentStorageArea.Vault,
            fileName,
            contentType,
            actor,
            cancellationToken);
    }

    private async Task<DeliveryAcceptance> PrepareDeliveryAcceptanceAsync(
        Guid orderId,
        IReadOnlyDictionary<long, decimal> receivedLineQuantities,
        DateTime receivedAt,
        DateTime dueDate,
        string? note,
        User actor,
        bool validateSubmitter,
        CancellationToken cancellationToken)
    {
        if (receivedAt.Date > DateTime.UtcNow.Date || dueDate.Date < receivedAt.Date)
            throw new InvalidOperationException("Enter valid receipt and payable due dates.");
        if (receivedLineQuantities.Count == 0 || receivedLineQuantities.Values.Any(quantity => quantity <= 0))
            throw new InvalidOperationException("Receive at least one positive purchase order line quantity.");
        var order = await dbContext.PurchaseOrders.Include(item => item.Lines).ThenInclude(line => line.Allocations)
            .SingleOrDefaultAsync(item => item.Id == orderId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase order not found.");
        if (order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted))
            throw new InvalidOperationException("Only approved purchase orders can be received.");
        var costObjectIds = order.Lines.Where(line => receivedLineQuantities.ContainsKey(line.Id))
            .SelectMany(line => line.Allocations).Select(allocation => allocation.CostObjectId).Distinct().ToArray();
        var allocations = await dbContext.CostObjects.Where(item => costObjectIds.Contains(item.Id))
            .Select(item => new { item.Id, item.ProjectId }).ToListAsync(cancellationToken);
        if (allocations.Count != costObjectIds.Length || allocations.Any(item => !item.ProjectId.HasValue) ||
            (validateSubmitter && !await CanSubmitToProjectsAsync(allocations.Select(item => item.ProjectId!.Value).Distinct(), actor.Id, cancellationToken)))
            throw new UnauthorizedAccessException("You must be an active member of every project on the received lines.");

        var confirmedQuantities = await ConfirmedQuantitiesAsync(order.Id, cancellationToken);
        foreach (var requested in receivedLineQuantities)
        {
            var line = order.Lines.SingleOrDefault(item => item.Id == requested.Key)
                ?? throw new KeyNotFoundException("Purchase order line not found.");
            if (requested.Value > line.Quantity - confirmedQuantities.GetValueOrDefault(line.Id))
                throw new InvalidOperationException($"Receipt exceeds remaining quantity for line {line.Sequence}.");
        }
        var activeClaims = await dbContext.PurchaseOrderDeliveryClaims.AsNoTracking()
            .Where(claim => receivedLineQuantities.Keys.Contains(claim.PurchaseOrderLineId) && claim.ReleasedAt == null)
            .Select(claim => new { claim.ClaimedByDisplayName, claim.ClaimedById }).ToListAsync(cancellationToken);
        if (activeClaims.Count > 0)
            throw new InvalidOperationException($"Delivery acceptance application in progress ({activeClaims[0].ClaimedByDisplayName ?? activeClaims[0].ClaimedById}).");

        var acceptance = new DeliveryAcceptance
        {
            AcceptanceNo = await sequenceService.NextDeliveryAcceptanceNoAsync(cancellationToken), PurchaseOrderId = order.Id,
            Currency = order.Currency, AcceptedAt = receivedAt.Date, DueDate = dueDate.Date, ReceivingVersion = order.ReceivingVersion, Note = note?.Trim(),
            SubmittedById = actor.Id, SubmittedByDisplayName = actor.DisplayName
        };
        foreach (var requested in receivedLineQuantities.OrderBy(item => item.Key))
        {
            var line = order.Lines.Single(item => item.Id == requested.Key);
            acceptance.Lines.Add(new DeliveryAcceptanceLine
            {
                PurchaseOrderLineId = requested.Key,
                ReceivedQuantity = requested.Value,
                AcceptedAmount = decimal.Round(requested.Value * line.UnitPrice, 4, MidpointRounding.AwayFromZero)
            });
        }
        acceptance.Amount = acceptance.Lines.Sum(line => line.AcceptedAmount);
        dbContext.DeliveryAcceptances.Add(acceptance);
        foreach (var requested in receivedLineQuantities)
        {
            var existingClaim = await dbContext.PurchaseOrderDeliveryClaims.SingleOrDefaultAsync(claim => claim.PurchaseOrderLineId == requested.Key, cancellationToken);
            if (existingClaim is { ReleasedAt: null }) throw new InvalidOperationException("Delivery acceptance application is already in progress for this purchase order line.");
            if (existingClaim == null)
                dbContext.PurchaseOrderDeliveryClaims.Add(new PurchaseOrderDeliveryClaim { PurchaseOrderLineId = requested.Key, HeldDeliveryAcceptanceId = acceptance.Id, ClaimedById = actor.Id, ClaimedByDisplayName = actor.DisplayName });
            else
            {
                existingClaim.HeldDeliveryAcceptanceId = acceptance.Id; existingClaim.ClaimedById = actor.Id; existingClaim.ClaimedByDisplayName = actor.DisplayName;
                existingClaim.ClaimedAt = DateTime.UtcNow; existingClaim.ReleasedAt = null; existingClaim.ReleasedById = null; existingClaim.ReleasedByDisplayName = null; existingClaim.ReleaseReason = null;
            }
        }
        return acceptance;
    }

    public async Task SubmitDeliveryAcceptanceAsync(Guid acceptanceId, User actor, CancellationToken cancellationToken = default)
    {
        var acceptance = await dbContext.DeliveryAcceptances.Include(item => item.Lines).ThenInclude(line => line.PurchaseOrderLine)!
            .ThenInclude(line => line!.Allocations).Include(item => item.ApprovalTasks)
            .SingleOrDefaultAsync(item => item.Id == acceptanceId, cancellationToken) ?? throw new KeyNotFoundException("Delivery acceptance not found.");
        if (acceptance.SubmittedById != actor.Id || acceptance.Status is not (DeliveryAcceptanceStatus.Draft or DeliveryAcceptanceStatus.Returned))
            throw new UnauthorizedAccessException("Only the original submitter can submit this delivery acceptance.");
        if (!acceptance.IsCompleteReceiptDeclared.HasValue)
            throw new InvalidOperationException("Declare whether the purchase order is fully received after this batch before submitting.");
        var actualCompletion = await AllLinesPhysicallyConfirmedAsync(acceptance.PurchaseOrderId, acceptance.Id, cancellationToken);
        if (acceptance.IsCompleteReceiptDeclared.Value != actualCompletion)
            throw new InvalidOperationException(actualCompletion
                ? "This batch completes every remaining ordered quantity. Select that all ordered goods are physically received."
                : "This batch does not complete every remaining ordered quantity. Select that this is a partial receipt.");
        var evidence = await dbContext.AttachmentLinks.AsNoTracking().Include(link => link.Attachment)
            .Where(link => link.OwnerType == AttachmentOwnerType.DeliveryAcceptance && link.OwnerId == acceptance.Id.ToString() && link.RemovedAt == null)
            .Select(link => new { link.Category, link.Attachment!.OriginalFileName }).ToListAsync(cancellationToken);
        if (!evidence.Any(link => link.Category == AttachmentCategory.Receipt && IsPhotoEvidence(link.OriginalFileName)))
            throw new InvalidOperationException("Upload at least one JPG, JPEG, or PNG on-site receipt photo before submitting.");
        if (!evidence.Any(link => link.Category == AttachmentCategory.Delivery && IsPdfEvidence(link.OriginalFileName)))
            throw new InvalidOperationException("Upload at least one delivery, receipt, or sign-off PDF note before submitting.");
        var costObjectIds = acceptance.Lines.SelectMany(line => line.PurchaseOrderLine!.Allocations).Select(allocation => allocation.CostObjectId).Distinct().ToArray();
        var projects = await dbContext.CostObjects.Where(item => costObjectIds.Contains(item.Id)).Select(item => new { item.ProjectId, Project = item.Project! }).ToListAsync(cancellationToken);
        if (projects.Any(item => !item.ProjectId.HasValue) || !await CanSubmitToProjectsAsync(projects.Select(item => item.ProjectId!.Value).Distinct(), actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("You must be an active member of every project on the received lines.");
        var attempt = acceptance.ApprovalAttempt + 1;
        acceptance.ApprovalAttempt = attempt; acceptance.SubmittedAt = DateTime.UtcNow;
        foreach (var group in projects.GroupBy(item => item.ProjectId!.Value))
        {
            var project = group.First().Project;
            if (string.IsNullOrWhiteSpace(project.ManagerId) || project.ManagerId == actor.Id) throw new InvalidOperationException("Each implicated project needs a manager other than the submitter.");
            acceptance.ApprovalTasks.Add(new DeliveryAcceptanceApprovalTask { Attempt = attempt, StepType = DeliveryAcceptanceApprovalStepType.ProjectManager, Sequence = 1, ProjectId = project.Id, AssigneeUserId = project.ManagerId, AssigneeDisplayName = project.Manager?.DisplayName, Status = DeliveryAcceptanceApprovalTaskStatus.Pending });
        }
        acceptance.Status = DeliveryAcceptanceStatus.ProjectManagerReview;
        auditService.Append("DeliveryAcceptance", acceptance.Id.ToString(), "PhysicalReceiptSubmitted", actor, after: new { acceptance.AcceptanceNo, acceptance.IsCompleteReceiptDeclared, Attempt = attempt });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task ActOnDeliveryAcceptanceAsync(long taskId, DeliveryAcceptanceApprovalTaskStatus action, string comment, User actor, bool canApproveFinance, CancellationToken cancellationToken = default)
    {
        if (action is not (DeliveryAcceptanceApprovalTaskStatus.Approved or DeliveryAcceptanceApprovalTaskStatus.Returned or DeliveryAcceptanceApprovalTaskStatus.Rejected)) throw new InvalidOperationException("Select an approval action.");
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var task = await dbContext.DeliveryAcceptanceApprovalTasks.Include(item => item.DeliveryAcceptance)!.ThenInclude(item => item!.Lines).ThenInclude(line => line.PurchaseOrderLine)!.ThenInclude(line => line!.Allocations)
            .Include(item => item.DeliveryAcceptance)!.ThenInclude(item => item!.ApprovalTasks).SingleOrDefaultAsync(item => item.Id == taskId, cancellationToken) ?? throw new KeyNotFoundException("Delivery acceptance task not found.");
        var acceptance = task.DeliveryAcceptance!;
        var authorized = task.Status == DeliveryAcceptanceApprovalTaskStatus.Pending && actor.Id != acceptance.SubmittedById && ((task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager && task.AssigneeUserId == actor.Id) || (task.StepType == DeliveryAcceptanceApprovalStepType.Finance && canApproveFinance && task.RequiredPermission == "CanApprovePurchaseOrders"));
        if (!authorized) throw new UnauthorizedAccessException("You cannot act on this delivery acceptance task.");
        task.Status = action; task.Comment = comment.Trim(); task.ActedById = actor.Id; task.ActedByDisplayName = actor.DisplayName; task.ActedAt = DateTime.UtcNow;
        if (action is DeliveryAcceptanceApprovalTaskStatus.Returned or DeliveryAcceptanceApprovalTaskStatus.Rejected)
        {
            foreach (var remaining in acceptance.ApprovalTasks.Where(item => item.Id != task.Id && item.Status is DeliveryAcceptanceApprovalTaskStatus.Pending or DeliveryAcceptanceApprovalTaskStatus.Waiting)) remaining.Status = DeliveryAcceptanceApprovalTaskStatus.Cancelled;
            acceptance.Status = action == DeliveryAcceptanceApprovalTaskStatus.Returned ? DeliveryAcceptanceStatus.Returned : DeliveryAcceptanceStatus.Rejected;
            if (action == DeliveryAcceptanceApprovalTaskStatus.Rejected) await ReleaseDeliveryClaimsAsync(acceptance.Id, actor, "Rejected", cancellationToken);
        }
        else if (task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager && acceptance.ApprovalTasks.Where(item => item.Attempt == task.Attempt && item.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager).All(item => item.Status == DeliveryAcceptanceApprovalTaskStatus.Approved))
        {
            acceptance.Status = DeliveryAcceptanceStatus.ProjectManagerApproved;
            await ReleaseDeliveryClaimsAsync(acceptance.Id, actor, "ProjectManagerApproved", cancellationToken);
            if (await AllLinesPhysicallyConfirmedAsync(acceptance.PurchaseOrderId, acceptance.Id, cancellationToken))
            {
                if (!await dbContext.DeliveryAcceptanceApprovalTasks.AnyAsync(item => item.DeliveryAcceptance!.PurchaseOrderId == acceptance.PurchaseOrderId && item.StepType == DeliveryAcceptanceApprovalStepType.Finance && (item.Status == DeliveryAcceptanceApprovalTaskStatus.Waiting || item.Status == DeliveryAcceptanceApprovalTaskStatus.Pending), cancellationToken))
                {
                    acceptance.ApprovalTasks.Add(new DeliveryAcceptanceApprovalTask { Attempt = task.Attempt, StepType = DeliveryAcceptanceApprovalStepType.Finance, Sequence = 2, RequiredPermission = "CanApprovePurchaseOrders", Status = DeliveryAcceptanceApprovalTaskStatus.Pending });
                    acceptance.Status = DeliveryAcceptanceStatus.FinanceReview;
                }
            }
        }
        if (task.StepType == DeliveryAcceptanceApprovalStepType.Finance && action == DeliveryAcceptanceApprovalTaskStatus.Approved)
        {
            await dbContext.SaveChangesAsync(cancellationToken); dbContext.ChangeTracker.Clear(); await FinalizeDeliveryAcceptancePostingAsync(acceptance.Id, actor, cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken); return;
        }
        auditService.Append("DeliveryAcceptance", acceptance.Id.ToString(), $"Task{action}", actor, metadata: new { task.Id, task.StepType });
        await dbContext.SaveChangesAsync(cancellationToken); if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task<bool> CanSubmitToProjectsAsync(IEnumerable<int> projectIds, string userId, CancellationToken cancellationToken)
    {
        var ids = projectIds.Distinct().ToArray();
        return ids.Length > 0 && await dbContext.Projects.CountAsync(project => ids.Contains(project.Id) && project.Status == ProjectStatus.Active &&
            (project.CreatedById == userId || project.ManagerId == userId || project.Members.Any(member => member.UserId == userId && member.IsActive)), cancellationToken) == ids.Length;
    }

    private async Task FinalizeDeliveryAcceptancePostingAsync(Guid financeAcceptanceId, User actor, CancellationToken cancellationToken)
    {
        var financeAcceptance = await dbContext.DeliveryAcceptances.Include(item => item.ApprovalTasks).SingleAsync(item => item.Id == financeAcceptanceId, cancellationToken);
        if (financeAcceptance.Status == DeliveryAcceptanceStatus.Approved) return;
        var order = await dbContext.PurchaseOrders.Include(item => item.Supplier).Include(item => item.Lines).ThenInclude(line => line.Allocations)
            .SingleAsync(item => item.Id == financeAcceptance.PurchaseOrderId, cancellationToken);
        if (order.BusinessStatus is not (PurchaseOrderBusinessStatus.Approved or PurchaseOrderBusinessStatus.PartiallyAccepted)) throw new InvalidOperationException("The purchase order is not available for posting.");
        var batches = await dbContext.DeliveryAcceptances.Include(item => item.Lines)
            .Where(item => item.PurchaseOrderId == order.Id && (item.Status == DeliveryAcceptanceStatus.ProjectManagerApproved || item.Status == DeliveryAcceptanceStatus.FinanceReview))
            .ToListAsync(cancellationToken);
        if (batches.Count == 0 || !await AllLinesPhysicallyConfirmedAsync(order.Id, null, cancellationToken))
            throw new InvalidOperationException("Finance posting requires project-manager confirmation of every ordered quantity.");
        if (await dbContext.Payables.AnyAsync(item => item.DeliveryAcceptance!.PurchaseOrderId == order.Id, cancellationToken)) return;

        await TouchOrderReceivingVersionAsync(order, cancellationToken);
        dbContext.Entry(order).State = EntityState.Detached;
        order = await dbContext.PurchaseOrders.Include(item => item.Supplier).Include(item => item.Lines).ThenInclude(line => line.Allocations)
            .SingleAsync(item => item.Id == financeAcceptance.PurchaseOrderId, cancellationToken);
        var receiptLinesByOrderLine = batches.SelectMany(batch => batch.Lines).ToLookup(line => line.PurchaseOrderLineId);
        var costs = new List<ProjectFinanceService.AcceptedPurchaseCostLine>();
        foreach (var line in order.Lines)
        {
            // Line claims serialize receipts for each line, even when receipt dates are backdated.
            var receiptLines = receiptLinesByOrderLine[line.Id].OrderBy(receiptLine => receiptLine.Id).ToList();
            if (receiptLines.Sum(receiptLine => receiptLine.ReceivedQuantity) != line.Quantity)
                throw new InvalidOperationException($"Physical receipt does not equal the ordered quantity for line {line.Sequence}.");

            var remainingAmount = line.GrossAmount;
            for (var i = 0; i < receiptLines.Count; i++)
            {
                var receiptLine = receiptLines[i];
                // The last receipt takes the tail. Cap earlier receipts if repeated rounding has already used the line total.
                receiptLine.AcceptedAmount = i == receiptLines.Count - 1
                    ? remainingAmount
                    : Math.Min(receiptLine.AcceptedAmount, remainingAmount);
                remainingAmount -= receiptLine.AcceptedAmount;
            }
            line.AcceptedAmount = line.GrossAmount;
            foreach (var allocation in line.Allocations.OrderBy(item => item.CostObjectId))
                costs.Add(new ProjectFinanceService.AcceptedPurchaseCostLine(allocation.CostObjectId, allocation.Amount));
        }
        foreach (var batch in batches)
        {
            batch.Amount = batch.Lines.Sum(line => line.AcceptedAmount);
            batch.AcceptedById = actor.Id; batch.AcceptedByDisplayName = actor.DisplayName; batch.ApprovedAt = DateTime.UtcNow; batch.Status = DeliveryAcceptanceStatus.Approved;
            await ReleaseDeliveryClaimsAsync(batch.Id, actor, "FinancePosted", cancellationToken);
        }
        var totalAmount = batches.Sum(batch => batch.Amount);
        dbContext.Payables.Add(new Payable { DeliveryAcceptanceId = financeAcceptance.Id, BuyerCompanyEntityId = order.BuyerCompanyEntityId, SupplierId = order.SupplierId, Currency = order.Currency, OriginalAmount = totalAmount, DueDate = financeAcceptance.DueDate });
        await projectFinanceService.RecordDeliveryAcceptanceCostsAsync(order, financeAcceptance, totalAmount, costs, actor, cancellationToken);
        order.BusinessStatus = PurchaseOrderBusinessStatus.Accepted; order.UpdateTime = DateTime.UtcNow;
        outboxService.Enqueue("DeliveryAccepted", new { financeAcceptance.Id, financeAcceptance.AcceptanceNo, OrderId = order.Id, Amount = totalAmount });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<Dictionary<long, decimal>> ConfirmedQuantitiesAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var lines = await dbContext.DeliveryAcceptanceLines.AsNoTracking()
            .Where(line => line.DeliveryAcceptance!.PurchaseOrderId == orderId &&
                (line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.ProjectManagerApproved ||
                 line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.FinanceReview ||
                 line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved))
            .Select(line => new { line.PurchaseOrderLineId, line.ReceivedQuantity })
            .ToListAsync(cancellationToken);
        return lines.GroupBy(line => line.PurchaseOrderLineId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.ReceivedQuantity));
    }

    private async Task<bool> AllLinesPhysicallyConfirmedAsync(Guid orderId, Guid? includingAcceptanceId, CancellationToken cancellationToken)
    {
        var lines = await dbContext.PurchaseOrderLines.AsNoTracking().Where(line => line.PurchaseOrderId == orderId)
            .Select(line => new { line.Id, line.Quantity }).ToListAsync(cancellationToken);
        var receiptLines = await dbContext.DeliveryAcceptanceLines.AsNoTracking()
            .Where(line => line.DeliveryAcceptance!.PurchaseOrderId == orderId &&
                (line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.ProjectManagerApproved ||
                 line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.FinanceReview ||
                 line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved ||
                 line.DeliveryAcceptanceId == includingAcceptanceId))
            .Select(line => new { line.PurchaseOrderLineId, line.ReceivedQuantity })
            .ToListAsync(cancellationToken);
        var quantities = receiptLines.GroupBy(line => line.PurchaseOrderLineId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.ReceivedQuantity));
        return lines.Count > 0 && lines.All(line => quantities.GetValueOrDefault(line.Id) == line.Quantity);
    }

    private async Task<string> ValidateDeliveryEvidenceAsync(string storagePath, User actor, bool isPhoto, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(storagePath))
            throw new InvalidOperationException(isPhoto
                ? "Upload at least one JPG, JPEG, or PNG on-site receipt photo."
                : "Upload at least one delivery, receipt, or sign-off PDF note.");

        var normalizedPath = storagePath.Replace('\\', '/');
        var expectedPrefix = $"business-attachments/{actor.Id}/";
        if (!normalizedPath.StartsWith(expectedPrefix, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The attachment is outside the current user's upload area.");
        var fileName = Path.GetFileName(normalizedPath);
        if (!string.Equals(normalizedPath, expectedPrefix + fileName, StringComparison.Ordinal) ||
            !ProcurementEvidenceFilePolicy.IsAllowedFileName(fileName) ||
            (isPhoto ? !IsPhotoEvidence(fileName) : !IsPdfEvidence(fileName)))
            throw new InvalidOperationException(isPhoto
                ? "The on-site receipt evidence must be a JPG, JPEG, or PNG photo."
                : "The delivery evidence must be a PDF note.");

        string physicalPath;
        try { physicalPath = storageService!.GetFilePhysicalPath(normalizedPath, isVault: true); }
        catch (ArgumentException) { throw new InvalidOperationException("The uploaded delivery evidence path is invalid."); }
        if (!File.Exists(physicalPath)) throw new FileNotFoundException("The uploaded file does not exist.", normalizedPath);
        await using var stream = new FileStream(physicalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (isPhoto)
        {
            var header = new byte[8];
            var bytesRead = await stream.ReadAsync(header, cancellationToken);
            var validImage = (bytesRead >= 3 && header.AsSpan(0, 3).SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF })) ||
                             (bytesRead >= 8 && header.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
            if (!validImage) throw new InvalidOperationException("The uploaded on-site receipt evidence is not a valid image.");
        }
        else
        {
            var header = new byte[5];
            if (await stream.ReadAsync(header, cancellationToken) != header.Length || !header.AsSpan().SequenceEqual("%PDF-"u8))
                throw new InvalidOperationException("The uploaded delivery evidence is not a valid PDF.");
        }
        return fileName;
    }

    private static bool IsPhotoEvidence(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".png", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPdfEvidence(string fileName) => Path.GetExtension(fileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    private static string PhotoContentType(string fileName) =>
        Path.GetExtension(fileName).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";

    private async Task ReleaseDeliveryClaimsAsync(Guid acceptanceId, User actor, string reason, CancellationToken cancellationToken)
    {
        var claims = await dbContext.PurchaseOrderDeliveryClaims
            .Where(claim => claim.HeldDeliveryAcceptanceId == acceptanceId && claim.ReleasedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var claim in claims)
        {
            claim.ReleasedAt = DateTime.UtcNow;
            claim.ReleasedById = actor.Id;
            claim.ReleasedByDisplayName = actor.DisplayName;
            claim.ReleaseReason = reason;
        }
    }

    private async Task<PurchaseOrder> EditableOrderAsync(Guid orderId, string userId, CancellationToken cancellationToken) =>
        await dbContext.PurchaseOrders.Include(item => item.Lines).ThenInclude(line => line.Allocations).SingleOrDefaultAsync(item =>
            item.Id == orderId && item.RequestedById == userId &&
            (item.BusinessStatus == PurchaseOrderBusinessStatus.Draft || item.BusinessStatus == PurchaseOrderBusinessStatus.Returned),
            cancellationToken) ?? throw new KeyNotFoundException("Editable purchase order not found.");

    private async Task<bool> CanUseProjectAsync(int projectId, string userId, CancellationToken cancellationToken) =>
        await dbContext.Projects.AnyAsync(project => project.Id == projectId &&
            (project.CreatedById == userId || project.ManagerId == userId || project.Members.Any(member => member.UserId == userId && member.IsActive)), cancellationToken);

    private static void ValidatePaymentTiming(string? terms, ContractPaymentTiming timing)
    {
        if (!Enum.IsDefined(timing)) throw new InvalidOperationException("Select a valid structured payment timing.");
        if (string.IsNullOrWhiteSpace(terms)) return;
        var beforeDelivery = terms.Contains("先付款后发货", StringComparison.Ordinal) ||
            terms.Contains("先款后货", StringComparison.Ordinal) ||
            terms.Contains("付款后发货", StringComparison.Ordinal) ||
            terms.Contains("payment before delivery", StringComparison.OrdinalIgnoreCase);
        if (beforeDelivery && timing == ContractPaymentTiming.AfterAcceptance)
            throw new InvalidOperationException("Structured payment timing contradicts the before-delivery contract terms.");
    }

    private async Task ValidateContractPaymentMilestonesAsync(PurchaseOrder order, CancellationToken cancellationToken)
    {
        if (!order.PurchaseContractId.HasValue) return;
        var contract = await dbContext.PurchaseContracts.SingleAsync(item => item.Id == order.PurchaseContractId.Value, cancellationToken);
        ValidatePaymentTiming(contract.PaymentTerms, contract.PaymentTiming);
        if (contract.PaymentTiming == ContractPaymentTiming.Unspecified)
        {
            if (!string.IsNullOrWhiteSpace(contract.PaymentTerms))
                throw new InvalidOperationException("Classify contract payment timing before final finance approval; free-text payment terms are not a payment gate.");
            return;
        }
        if (!Enum.IsDefined(contract.PaymentTiming))
            throw new InvalidOperationException("Contract payment timing is invalid.");
        if (contract.PaymentTiming is not (ContractPaymentTiming.BeforeDelivery or ContractPaymentTiming.Staged)) return;
        var milestones = await dbContext.PurchaseContractPaymentMilestones
            .Where(item => item.PurchaseOrderId == order.Id).ToListAsync(cancellationToken);
        var staged = contract.PaymentTiming == ContractPaymentTiming.Staged;
        if (milestones.Count == 0 || milestones.Any(item => item.PurchaseContractId != contract.Id ||
                (item.PaymentTiming != ContractPaymentTiming.BeforeDelivery &&
                 !(staged && item.PaymentTiming == ContractPaymentTiming.AfterAcceptance)) ||
                !item.InvoiceRequirementConfirmed || item.Amount <= 0 ||
                string.IsNullOrWhiteSpace(item.Trigger) || item.DueDate == DateTime.MinValue) ||
            milestones.Sum(item => item.Amount) != order.TotalAmount ||
            (staged && (!milestones.Any(item => item.PaymentTiming == ContractPaymentTiming.BeforeDelivery) ||
                        !milestones.Any(item => item.PaymentTiming == ContractPaymentTiming.AfterAcceptance))))
            throw new InvalidOperationException("The structured payment plan must cover exactly the order total, confirm invoice requirements, and include both advance and after-acceptance stages for a staged contract.");
    }

    private async Task TouchContractFinancialVersionAsync(PurchaseContract contract, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational()) { contract.FinancialVersion++; return; }
        var expected = contract.FinancialVersion;
        var updated = await dbContext.PurchaseContracts.Where(item => item.Id == contract.Id && item.Status == PurchaseContractStatus.Active && item.FinancialVersion == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.FinancialVersion, item => item.FinancialVersion + 1), cancellationToken);
        if (updated != 1) throw new DbUpdateConcurrencyException("The purchase contract balance changed concurrently.");
        Synchronize(dbContext.Entry(contract).Property(item => item.FinancialVersion), expected + 1);
    }

    private async Task TouchOrderReceivingVersionAsync(PurchaseOrder order, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational()) { order.ReceivingVersion++; return; }
        var expected = order.ReceivingVersion;
        var updated = await dbContext.PurchaseOrders.Where(item => item.Id == order.Id && item.ReceivingVersion == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReceivingVersion, item => item.ReceivingVersion + 1), cancellationToken);
        if (updated != 1) throw new DbUpdateConcurrencyException("The purchase order acceptance balance changed concurrently.");
        Synchronize(dbContext.Entry(order).Property(item => item.ReceivingVersion), expected + 1);
    }

    private static void Synchronize(Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry property, long value)
    {
        property.CurrentValue = value;
        property.OriginalValue = value;
        property.IsModified = false;
    }

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
}
