using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Billing;

public class BillingService(
    EmployeeCenterDbContext dbContext,
    DocumentSequenceService documentSequenceService,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService,
    StorageService? storageService = null) : IScopedDependency
{
    private readonly ProjectNodePolicyService _projectNodePolicyService = new(dbContext);

    private static readonly InvoiceApplicationBusinessStatus[] ReservedApplicationStatuses =
    [
        InvoiceApplicationBusinessStatus.ProjectApproval,
        InvoiceApplicationBusinessStatus.FinanceReview,
        InvoiceApplicationBusinessStatus.Approved,
        InvoiceApplicationBusinessStatus.PartiallyIssued
    ];

    public async Task<SalesContract> CreateContractAsync(
        string contractNo,
        string name,
        int projectId,
        int sellerCompanyEntityId,
        int customerId,
        int? archiveContractId,
        string currency,
        decimal amount,
        decimal taxRate,
        bool taxIncluded,
        string? invoiceTitle,
        string? paymentTerms,
        DateTime signedAt,
        DateTime? effectiveUntil,
        string? ownerId,
        User actor,
        bool canViewPrivateArchives,
        CancellationToken cancellationToken = default)
    {
        var project = await dbContext.Projects.SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken)
            ?? throw new InvalidOperationException("Select an existing project.");
        if (project.Status != ProjectStatus.Active)
        {
            throw new InvalidOperationException("Sales contracts can only be created for active projects.");
        }
        if (project.CustomerId != customerId || project.OwningCompanyEntityId != sellerCompanyEntityId)
        {
            throw new InvalidOperationException("The customer and seller must match the project.");
        }
        var normalizedCurrency = await currencyService.RequireActiveAsync(currency, cancellationToken);
        if (normalizedCurrency != project.Currency)
            throw new InvalidOperationException("Sales contract currency must match the project currency.");
        if (!await dbContext.CompanyEntities.AnyAsync(entity => entity.Id == sellerCompanyEntityId &&
                entity.IsActive && entity.CanOwnProjects, cancellationToken))
        {
            throw new InvalidOperationException("Select an active seller with the owning company role.");
        }
        if (!await dbContext.Customers.AnyAsync(customer => customer.Id == customerId && customer.IsActive &&
                customer.CompanyEntity != null && customer.CompanyEntity.IsActive && customer.CompanyEntity.CanBeCustomer,
                cancellationToken))
        {
            throw new InvalidOperationException("Select an active company with the customer role.");
        }
        if (amount <= 0 || taxRate < 0 || taxRate > 1)
        {
            throw new InvalidOperationException("Enter a valid contract amount and tax rate.");
        }
        await currencyService.ValidateAmountScaleAsync(project.Currency, amount, "Contract amount", cancellationToken: cancellationToken);
        if (effectiveUntil.HasValue && effectiveUntil.Value.Date < signedAt.Date)
        {
            throw new InvalidOperationException("Contract expiry cannot be earlier than the signing date.");
        }
        if (archiveContractId.HasValue && !await dbContext.Contracts.AnyAsync(item =>
                item.Id == archiveContractId && (item.IsPublic || canViewPrivateArchives), cancellationToken))
        {
            throw new InvalidOperationException("Select a contract archive file you are allowed to view.");
        }
        if (!string.IsNullOrWhiteSpace(ownerId) && !await dbContext.Users.AnyAsync(user => user.Id == ownerId, cancellationToken))
        {
            throw new InvalidOperationException("Select an existing contract owner.");
        }

        var contract = new SalesContract
        {
            ContractNo = contractNo.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            ProjectId = projectId,
            SellerCompanyEntityId = sellerCompanyEntityId,
            CustomerId = customerId,
            ArchiveContractId = archiveContractId,
            Currency = normalizedCurrency,
            ContractAmount = amount,
            TaxRate = taxRate,
            TaxIncluded = taxIncluded,
            InvoiceTitle = invoiceTitle?.Trim(),
            PaymentTerms = paymentTerms?.Trim(),
            SignedAt = signedAt.Date,
            EffectiveUntil = effectiveUntil?.Date,
            Status = SalesContractStatus.Draft,
            OwnerId = string.IsNullOrWhiteSpace(ownerId) ? null : ownerId,
            CreatedById = actor.Id
        };
        dbContext.SalesContracts.Add(contract);
        auditService.Append("SalesContract", contract.Id.ToString(), "Created", actor, after: new
        {
            contract.ContractNo,
            contract.Name,
            contract.ProjectId,
            contract.SellerCompanyEntityId,
            contract.CustomerId,
            contract.Currency,
            contract.ContractAmount,
            contract.TaxRate
        });
        outboxService.Enqueue("SalesContractCreated", new { contract.Id, contract.ContractNo, contract.ProjectId });
        await dbContext.SaveChangesAsync(cancellationToken);
        return contract;
    }

    public async Task ActivateContractAsync(Guid contractId, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        var projectId = await GetContractProjectIdAsync(contractId, cancellationToken);
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        await LockProjectBillingAggregateAsync(projectId, cancellationToken);
        var contract = await dbContext.SalesContracts.Include(item => item.InvoicePlans)
            .SingleOrDefaultAsync(item => item.Id == contractId && item.ProjectId == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Sales contract not found.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("The sales contract changed concurrently.");
        if (contract.Status != SalesContractStatus.Draft) throw new InvalidOperationException("Only draft contracts can be activated.");
        await TouchFinancialVersionAsync(contract, cancellationToken);
        var currencyDecimalPlaces = await currencyService.GetDecimalPlacesAsync(contract.Currency, cancellationToken);
        var billingLimit = GetBillingLimit(contract.ContractAmount, contract.TaxRate, contract.TaxIncluded, currencyDecimalPlaces);
        var plannedTotal = contract.InvoicePlans.Sum(plan => plan.PlannedAmount);
        if (contract.InvoicePlans.Count == 0 || plannedTotal != billingLimit)
        {
            var difference = billingLimit - plannedTotal;
            var detail = difference > 0
                ? $"The invoice plans are short by {contract.Currency} {difference:N2}."
                : $"The invoice plans exceed the limit by {contract.Currency} {Math.Abs(difference):N2}.";
            throw new InvalidOperationException(
                $"Invoice plans must cover exactly {contract.Currency} {billingLimit:N2} before activation. {detail}");
        }
        await ValidateContractPlanNodesForActivationAsync(contract, cancellationToken);
        contract.Status = SalesContractStatus.Active;
        contract.UpdateTime = DateTime.UtcNow;
        foreach (var plan in contract.InvoicePlans.Where(plan => plan.Status == InvoicePlanStatus.Draft))
        {
            plan.Status = InvoicePlanStatus.Ready;
        }
        auditService.Append("SalesContract", contract.Id.ToString(), "Activated", actor);
        outboxService.Enqueue("SalesContractActivated", new { contract.Id, contract.ContractNo });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<InvoicePlan> AddInvoicePlanAsync(
        Guid contractId,
        string stageName,
        int? projectNodeId,
        decimal plannedAmount,
        DateTime plannedInvoiceDate,
        DateTime? expectedReceiptDate,
        string? triggerDescription,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var projectId = await GetContractProjectIdAsync(contractId, cancellationToken);
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        await LockProjectBillingAggregateAsync(projectId, cancellationToken);
        var contract = await dbContext.SalesContracts.Include(item => item.InvoicePlans)
            .SingleOrDefaultAsync(item => item.Id == contractId && item.ProjectId == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Sales contract not found.");
        RequireDraftContract(contract);
        ValidatePlanTextAndDates(stageName, triggerDescription, plannedInvoiceDate, expectedReceiptDate);
        await currencyService.ValidateAmountScaleAsync(contract.Currency, plannedAmount, "Planned amount", cancellationToken: cancellationToken);
        await ValidatePlanAmountAsync(contract, plannedAmount, null, cancellationToken);
        await ValidateProjectNodeAsync(contract, projectNodeId, null, cancellationToken);
        await TouchFinancialVersionAsync(contract, cancellationToken);
        await ValidatePlanAmountAsync(contract, plannedAmount, null, cancellationToken);
        await ValidateProjectNodeAsync(contract, projectNodeId, null, cancellationToken);
        var nextSequence = await dbContext.InvoicePlans
            .Where(plan => plan.SalesContractId == contract.Id)
            .Select(plan => (int?)plan.Sequence)
            .MaxAsync(cancellationToken) ?? 0;
        var plan = new InvoicePlan
        {
            SalesContractId = contract.Id,
            Sequence = nextSequence + 1,
            StageName = stageName.Trim(),
            ProjectNodeId = projectNodeId,
            PlannedAmount = plannedAmount,
            PlannedInvoiceDate = plannedInvoiceDate.Date,
            ExpectedReceiptDate = expectedReceiptDate?.Date,
            TriggerDescription = NormalizeOptional(triggerDescription)
        };
        dbContext.InvoicePlans.Add(plan);
        contract.UpdateTime = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        auditService.Append("InvoicePlan", plan.Id.ToString(), "Created", actor, after: PlanSnapshot(plan));
        outboxService.Enqueue("InvoicePlanAdded", new
        {
            ContractId = contract.Id,
            PlanId = plan.Id,
            plan.Sequence,
            plan.ProjectNodeId,
            plan.PlannedAmount
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return plan;
    }

    public async Task EditInvoicePlanAsync(
        Guid contractId,
        long planId,
        long expectedVersion,
        string stageName,
        int? projectNodeId,
        decimal plannedAmount,
        DateTime plannedInvoiceDate,
        DateTime? expectedReceiptDate,
        string? triggerDescription,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var projectId = await GetContractProjectIdAsync(contractId, cancellationToken);
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        await LockProjectBillingAggregateAsync(projectId, cancellationToken);
        var contract = await dbContext.SalesContracts
            .SingleOrDefaultAsync(item => item.Id == contractId && item.ProjectId == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Sales contract not found.");
        RequireDraftContract(contract);
        var plan = await dbContext.InvoicePlans
            .SingleOrDefaultAsync(item => item.Id == planId && item.SalesContractId == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice plan not found.");
        if (plan.Version != expectedVersion) throw new DbUpdateConcurrencyException("The invoice plan changed concurrently.");
        if (plan.Status != InvoicePlanStatus.Draft) throw new InvalidOperationException("Only draft invoice plans can be edited.");
        if (await dbContext.InvoiceApplications.AnyAsync(item => item.InvoicePlanId == planId, cancellationToken))
            throw new InvalidOperationException("This invoice plan is referenced by an invoice application and cannot be edited.");
        ValidatePlanTextAndDates(stageName, triggerDescription, plannedInvoiceDate, expectedReceiptDate);
        await currencyService.ValidateAmountScaleAsync(contract.Currency, plannedAmount, "Planned amount", cancellationToken: cancellationToken);
        await ValidatePlanAmountAsync(contract, plannedAmount, plan.Id, cancellationToken);
        await ValidateProjectNodeAsync(contract, projectNodeId, plan.Id, cancellationToken);
        await TouchFinancialVersionAsync(contract, cancellationToken);
        await ValidatePlanAmountAsync(contract, plannedAmount, plan.Id, cancellationToken);
        await ValidateProjectNodeAsync(contract, projectNodeId, plan.Id, cancellationToken);
        var before = PlanSnapshot(plan);
        plan.StageName = stageName.Trim();
        plan.ProjectNodeId = projectNodeId;
        plan.PlannedAmount = plannedAmount;
        plan.PlannedInvoiceDate = plannedInvoiceDate.Date;
        plan.ExpectedReceiptDate = expectedReceiptDate?.Date;
        plan.TriggerDescription = NormalizeOptional(triggerDescription);
        plan.UpdateTime = DateTime.UtcNow;
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoicePlan", plan.Id.ToString(), "Updated", actor, before: before, after: PlanSnapshot(plan));
        outboxService.Enqueue("InvoicePlanUpdated", new
        {
            ContractId = contract.Id,
            PlanId = plan.Id,
            Before = before,
            After = PlanSnapshot(plan)
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task DeleteInvoicePlanAsync(
        Guid contractId,
        long planId,
        long expectedVersion,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var projectId = await GetContractProjectIdAsync(contractId, cancellationToken);
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        await LockProjectBillingAggregateAsync(projectId, cancellationToken);
        var contract = await dbContext.SalesContracts
            .SingleOrDefaultAsync(item => item.Id == contractId && item.ProjectId == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Sales contract not found.");
        RequireDraftContract(contract);
        var plan = await dbContext.InvoicePlans
            .SingleOrDefaultAsync(item => item.Id == planId && item.SalesContractId == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice plan not found.");
        if (plan.Version != expectedVersion) throw new DbUpdateConcurrencyException("The invoice plan changed concurrently.");
        if (plan.Status != InvoicePlanStatus.Draft) throw new InvalidOperationException("Only draft invoice plans can be deleted.");
        if (await dbContext.InvoiceApplications.AnyAsync(item => item.InvoicePlanId == planId, cancellationToken))
            throw new InvalidOperationException("This invoice plan is referenced by an invoice application and cannot be deleted.");
        await TouchFinancialVersionAsync(contract, cancellationToken);
        var before = PlanSnapshot(plan);
        dbContext.InvoicePlans.Remove(plan);
        contract.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoicePlan", plan.Id.ToString(), "Deleted", actor, before: before);
        outboxService.Enqueue("InvoicePlanDeleted", new { ContractId = contract.Id, PlanId = plan.Id, Before = before });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<InvoiceApplication> CreateApplicationDraftAsync(
        Guid contractId,
        long? invoicePlanId,
        decimal requestedAmount,
        DateTime requestedInvoiceDate,
        string? reason,
        User applicant,
        CancellationToken cancellationToken = default)
    {
        var projectId = await GetContractProjectIdAsync(contractId, cancellationToken);
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        await LockProjectBillingAggregateAsync(projectId, cancellationToken);
        var contract = await dbContext.SalesContracts.Include(item => item.Project)
            .SingleOrDefaultAsync(item => item.Id == contractId && item.ProjectId == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Sales contract not found.");
        if (contract.Status != SalesContractStatus.Active)
        {
            throw new InvalidOperationException("Invoice applications require an active contract.");
        }
        if (contract.Project == null || !await CanUseProjectAsync(contract.Project, applicant.Id, cancellationToken))
        {
            throw new UnauthorizedAccessException("You are not a participant of this contract's project.");
        }
        if (requestedAmount <= 0) throw new InvalidOperationException("Requested amount must be greater than zero.");
        await currencyService.ValidateAmountScaleAsync(contract.Currency, requestedAmount, "Requested amount", cancellationToken: cancellationToken);
        if (invoicePlanId.HasValue && !await dbContext.InvoicePlans.AnyAsync(plan =>
                plan.Id == invoicePlanId && plan.SalesContractId == contractId && plan.Status != InvoicePlanStatus.Cancelled,
                cancellationToken))
        {
            throw new InvalidOperationException("Select an active invoice plan from this contract.");
        }

        var application = new InvoiceApplication
        {
            ApplicationNo = await documentSequenceService.NextInvoiceApplicationNoAsync(cancellationToken),
            SalesContractId = contractId,
            InvoicePlanId = invoicePlanId,
            ApplicantId = applicant.Id,
            ApplicantDisplayName = applicant.DisplayName,
            RequestedAmount = requestedAmount,
            Currency = contract.Currency,
            Reason = reason?.Trim(),
            RequestedInvoiceDate = requestedInvoiceDate.Date
        };
        var (netAmount, taxAmount) = SplitGrossAmount(requestedAmount, contract.TaxRate);
        application.Lines.Add(new InvoiceApplicationLine
        {
            Sequence = 1,
            Description = contract.InvoiceTitle ?? contract.Name,
            Quantity = 1,
            UnitPrice = requestedAmount,
            TaxRate = contract.TaxRate,
            NetAmount = netAmount,
            TaxAmount = taxAmount,
            GrossAmount = requestedAmount
        });
        dbContext.InvoiceApplications.Add(application);
        auditService.Append("InvoiceApplication", application.Id.ToString(), "Created", applicant, after: new
        {
            application.ApplicationNo,
            application.SalesContractId,
            application.InvoicePlanId,
            application.RequestedAmount
        });
        outboxService.Enqueue("InvoiceApplicationCreated", new { application.Id, application.ApplicationNo });
        await TouchFinancialVersionAsync(contract, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return application;
    }

    public async Task UpdateApplicationDraftAsync(
        Guid applicationId,
        long expectedVersion,
        long? invoicePlanId,
        decimal requestedAmount,
        DateTime requestedInvoiceDate,
        string? reason,
        User applicant,
        CancellationToken cancellationToken = default)
    {
        var projectId = await dbContext.InvoiceApplications.AsNoTracking()
            .Where(item => item.Id == applicationId && item.ApplicantId == applicant.Id)
            .Select(item => (int?)item.SalesContract!.ProjectId)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Invoice application not found.");
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        await LockProjectBillingAggregateAsync(projectId, cancellationToken);
        var application = await dbContext.InvoiceApplications
            .Include(item => item.SalesContract)
            .Include(item => item.InvoicePlan)
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.Id == applicationId && item.ApplicantId == applicant.Id &&
                                          item.SalesContract!.ProjectId == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice application not found.");
        if (application.Version != expectedVersion) throw new DbUpdateConcurrencyException("The application changed concurrently.");
        if (application.BusinessStatus is not (InvoiceApplicationBusinessStatus.Draft or InvoiceApplicationBusinessStatus.Returned))
            throw new InvalidOperationException("Only draft or returned applications can be edited.");
        if (requestedAmount <= 0) throw new InvalidOperationException("Requested amount must be greater than zero.");
        await currencyService.ValidateAmountScaleAsync(application.Currency, requestedAmount, "Requested amount", cancellationToken: cancellationToken);
        if (invoicePlanId.HasValue && !await dbContext.InvoicePlans.AnyAsync(plan =>
                plan.Id == invoicePlanId && plan.SalesContractId == application.SalesContractId && plan.Status != InvoicePlanStatus.Cancelled,
                cancellationToken))
            throw new InvalidOperationException("Select an active invoice plan from this contract.");
        var contract = application.SalesContract!;
        var (netAmount, taxAmount) = SplitGrossAmount(requestedAmount, contract.TaxRate);
        var line = application.Lines.Single();
        application.InvoicePlanId = invoicePlanId;
        application.RequestedAmount = requestedAmount;
        application.RequestedInvoiceDate = requestedInvoiceDate.Date;
        application.Reason = reason?.Trim();
        application.UpdateTime = DateTime.UtcNow;
        line.UnitPrice = requestedAmount;
        line.NetAmount = netAmount;
        line.TaxAmount = taxAmount;
        line.GrossAmount = requestedAmount;
        auditService.Append("InvoiceApplication", application.Id.ToString(), "DraftUpdated", applicant, after: new
        {
            application.InvoicePlanId,
            application.RequestedAmount,
            application.RequestedInvoiceDate
        });
        outboxService.Enqueue("InvoiceApplicationDraftUpdated", new { application.Id, application.ApplicationNo });
        await TouchFinancialVersionAsync(contract, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SubmitApplicationAsync(
        Guid applicationId,
        long expectedVersion,
        User applicant,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var application = await dbContext.InvoiceApplications
            .Include(item => item.SalesContract)!.ThenInclude(contract => contract!.Project)
            .Include(item => item.InvoicePlan)
            .Include(item => item.ApprovalTasks)
            .SingleOrDefaultAsync(item => item.Id == applicationId && item.ApplicantId == applicant.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice application not found.");
        if (application.Version != expectedVersion) throw new DbUpdateConcurrencyException("The application changed concurrently.");
        if (application.BusinessStatus is not (InvoiceApplicationBusinessStatus.Draft or InvoiceApplicationBusinessStatus.Returned))
        {
            throw new InvalidOperationException("Only draft or returned applications can be submitted.");
        }
        var contract = application.SalesContract!;
        if (contract.Status != SalesContractStatus.Active) throw new InvalidOperationException("The sales contract is not active.");
        if (contract.Project == null || !await CanUseProjectAsync(contract.Project, applicant.Id, cancellationToken))
        {
            throw new UnauthorizedAccessException("You are no longer a participant of this contract's project.");
        }
        await TouchFinancialVersionAsync(contract, cancellationToken);
        var available = await ContractAvailableAmountAsync(contract.Id, application.Id, cancellationToken);
        if (application.RequestedAmount > available)
        {
            throw new InvalidOperationException($"The requested amount exceeds the contract balance of {available:N2}.");
        }
        if (application.InvoicePlanId.HasValue)
        {
            var planAvailable = await PlanAvailableAmountAsync(application.InvoicePlanId.Value, application.Id, cancellationToken);
            if (application.RequestedAmount > planAvailable)
            {
                throw new InvalidOperationException($"The requested amount exceeds the invoice plan balance of {planAvailable:N2}.");
            }
        }
        var project = contract.Project!;
        var assigneeId = project.ManagerId;
        if (string.IsNullOrWhiteSpace(assigneeId)) throw new InvalidOperationException("The project has no manager.");
        if (assigneeId == applicant.Id)
        {
            assigneeId = applicant.ManagerId;
            if (string.IsNullOrWhiteSpace(assigneeId) || assigneeId == applicant.Id)
            {
                throw new InvalidOperationException("An independent project approver is required.");
            }
        }
        var assigneeName = await dbContext.Users.Where(user => user.Id == assigneeId)
            .Select(user => user.DisplayName).SingleAsync(cancellationToken);
        var attempt = (application.ApprovalTasks.Count == 0 ? 0 : application.ApprovalTasks.Max(task => task.Attempt)) + 1;
        foreach (var oldTask in application.ApprovalTasks.Where(task => task.Status is InvoiceApprovalTaskStatus.Pending or InvoiceApprovalTaskStatus.Waiting))
        {
            oldTask.Status = InvoiceApprovalTaskStatus.Cancelled;
        }
        application.ApprovalTasks.Add(new InvoiceApprovalTask
        {
            Attempt = attempt,
            StepType = InvoiceApprovalStepType.ProjectManager,
            Sequence = 1,
            AssigneeUserId = assigneeId,
            AssigneeDisplayName = assigneeName,
            Status = InvoiceApprovalTaskStatus.Pending
        });
        application.ApprovalTasks.Add(new InvoiceApprovalTask
        {
            Attempt = attempt,
            StepType = InvoiceApprovalStepType.Finance,
            Sequence = 2,
            RequiredPermission = AppPermissionNames.CanApproveInvoiceApplications,
            Status = InvoiceApprovalTaskStatus.Waiting
        });
        application.BusinessStatus = InvoiceApplicationBusinessStatus.ProjectApproval;
        application.ApprovalStatus = InvoiceApplicationApprovalStatus.Pending;
        application.SubmittedAt = DateTime.UtcNow;
        application.UpdateTime = DateTime.UtcNow;
        if (application.InvoicePlan != null)
        {
            await RecalculatePlanStatusAsync(
                application.InvoicePlan,
                application.Id,
                application.BusinessStatus,
                cancellationToken: cancellationToken);
        }
        auditService.Append("InvoiceApplication", application.Id.ToString(), "Submitted", applicant, metadata: new { application.RequestedAmount });
        outboxService.Enqueue("InvoiceApplicationSubmitted", new { application.Id, application.ApplicationNo, application.RequestedAmount });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ActOnApplicationAsync(
        long taskId,
        InvoiceApprovalTaskStatus action,
        string? comment,
        User actor,
        bool canApproveFinance,
        bool permanentRejectConfirmed,
        CancellationToken cancellationToken = default)
    {
        if (action is not (InvoiceApprovalTaskStatus.Approved or InvoiceApprovalTaskStatus.Returned or InvoiceApprovalTaskStatus.Rejected))
            throw new InvalidOperationException("Invalid approval action.");
        if (comment?.Length > 500)
            throw new InvalidOperationException("Approval comments and reasons cannot exceed 500 characters.");
        var normalizedComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (action is InvoiceApprovalTaskStatus.Returned or InvoiceApprovalTaskStatus.Rejected && normalizedComment == null)
            throw new InvalidOperationException("A reason is required when returning or rejecting an invoice application.");
        if (action == InvoiceApprovalTaskStatus.Rejected && !permanentRejectConfirmed)
            throw new InvalidOperationException("Permanent rejection must be explicitly confirmed.");
        if (action != InvoiceApprovalTaskStatus.Rejected && permanentRejectConfirmed)
            throw new InvalidOperationException("Permanent rejection confirmation is only valid for a rejected action.");

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var task = await dbContext.InvoiceApprovalTasks
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.ApprovalTasks)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.InvoicePlan)
            .SingleOrDefaultAsync(item => item.Id == taskId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice approval task not found.");
        var application = task.InvoiceApplication!;
        if (task.Status != InvoiceApprovalTaskStatus.Pending) throw new InvalidOperationException("Only pending tasks can be processed.");
        if (task.StepType == InvoiceApprovalStepType.ProjectManager && task.AssigneeUserId != actor.Id)
            throw new UnauthorizedAccessException("This task is assigned to another user.");
        if (task.StepType == InvoiceApprovalStepType.Finance && !canApproveFinance)
            throw new UnauthorizedAccessException("Finance approval permission is required.");
        if (application.ApplicantId == actor.Id) throw new InvalidOperationException("You cannot approve your own invoice application.");

        task.Status = action;
        task.ActedById = actor.Id;
        task.ActedByDisplayName = actor.DisplayName;
        task.Comment = normalizedComment;
        task.ActedAt = DateTime.UtcNow;
        if (action is InvoiceApprovalTaskStatus.Returned or InvoiceApprovalTaskStatus.Rejected)
        {
            foreach (var other in application.ApprovalTasks.Where(value => value.Id != task.Id && value.Status is InvoiceApprovalTaskStatus.Pending or InvoiceApprovalTaskStatus.Waiting))
                other.Status = InvoiceApprovalTaskStatus.Cancelled;
            application.BusinessStatus = action == InvoiceApprovalTaskStatus.Returned
                ? InvoiceApplicationBusinessStatus.Returned
                : InvoiceApplicationBusinessStatus.Rejected;
            application.ApprovalStatus = action == InvoiceApprovalTaskStatus.Returned
                ? InvoiceApplicationApprovalStatus.Returned
                : InvoiceApplicationApprovalStatus.Rejected;
            await TouchFinancialVersionAsync(application.SalesContract!, cancellationToken);
            if (application.InvoicePlan != null)
            {
                await RecalculatePlanStatusAsync(
                    application.InvoicePlan,
                    application.Id,
                    application.BusinessStatus,
                    cancellationToken: cancellationToken);
            }
        }
        else if (task.StepType == InvoiceApprovalStepType.ProjectManager)
        {
            var financeTask = application.ApprovalTasks.Single(value => value.Attempt == task.Attempt && value.StepType == InvoiceApprovalStepType.Finance);
            financeTask.Status = InvoiceApprovalTaskStatus.Pending;
            application.BusinessStatus = InvoiceApplicationBusinessStatus.FinanceReview;
        }
        else
        {
            application.BusinessStatus = InvoiceApplicationBusinessStatus.Approved;
            application.ApprovalStatus = InvoiceApplicationApprovalStatus.Approved;
            application.ApprovedAt = DateTime.UtcNow;
        }
        application.UpdateTime = DateTime.UtcNow;
        var rejectConfirmationEvidence = action == InvoiceApprovalTaskStatus.Rejected && permanentRejectConfirmed;
        auditService.Append("InvoiceApplication", application.Id.ToString(), $"Task{action}", actor, metadata: new
        {
            task.Id,
            Step = task.StepType.ToString(),
            PermanentRejectConfirmed = rejectConfirmationEvidence
        });
        outboxService.Enqueue("InvoiceApprovalTaskActed", new
        {
            ApplicationId = application.Id,
            TaskId = task.Id,
            Action = action.ToString(),
            Status = application.BusinessStatus.ToString(),
            PermanentRejectConfirmed = rejectConfirmationEvidence
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task WithdrawApplicationAsync(Guid applicationId, User applicant, CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var application = await dbContext.InvoiceApplications
            .Include(item => item.ApprovalTasks)
            .Include(item => item.SalesContract)
            .Include(item => item.InvoicePlan)
            .SingleOrDefaultAsync(item => item.Id == applicationId && item.ApplicantId == applicant.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice application not found.");
        if (application.BusinessStatus is not (InvoiceApplicationBusinessStatus.ProjectApproval or InvoiceApplicationBusinessStatus.FinanceReview))
            throw new InvalidOperationException("Only applications in approval can be withdrawn.");
        foreach (var task in application.ApprovalTasks.Where(value => value.Status is InvoiceApprovalTaskStatus.Pending or InvoiceApprovalTaskStatus.Waiting))
            task.Status = InvoiceApprovalTaskStatus.Cancelled;
        application.BusinessStatus = InvoiceApplicationBusinessStatus.Withdrawn;
        application.ApprovalStatus = InvoiceApplicationApprovalStatus.Cancelled;
        application.UpdateTime = DateTime.UtcNow;
        if (application.InvoicePlan != null)
        {
            await RecalculatePlanStatusAsync(
                application.InvoicePlan,
                application.Id,
                application.BusinessStatus,
                cancellationToken: cancellationToken);
        }
        await TouchFinancialVersionAsync(application.SalesContract!, cancellationToken);
        auditService.Append("InvoiceApplication", application.Id.ToString(), "Withdrawn", applicant);
        outboxService.Enqueue("InvoiceApplicationWithdrawn", new { application.Id, application.ApplicationNo });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<SalesInvoiceIssuanceBatch> QueueIssuedSalesInvoiceBatchForRecognitionAsync(
        Guid applicationId,
        IReadOnlyCollection<Guid> attachmentIds,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (attachmentIds.Count == 0)
            throw new InvalidOperationException("Upload at least one issued sales invoice file.");
        if (attachmentIds.Count != attachmentIds.Distinct().Count())
            throw new InvalidOperationException("An issued sales invoice file can only appear once in a batch.");

        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        var application = await dbContext.InvoiceApplications
            .Include(item => item.SalesContract)
            .SingleOrDefaultAsync(item => item.Id == applicationId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice application not found.");
        if (application.BusinessStatus != InvoiceApplicationBusinessStatus.Approved)
            throw new InvalidOperationException("Only approved, not yet issued applications can accept one issued-invoice batch.");
        if (application.IssuedInvoiceBatchSubmittedAt.HasValue ||
            await dbContext.SalesInvoiceIssuanceBatches.AnyAsync(batch => batch.InvoiceApplicationId == applicationId, cancellationToken))
            throw new InvalidOperationException("This invoice application already has its one permitted issued-invoice batch.");

        var attachments = await dbContext.Attachments.Where(item =>
                attachmentIds.Contains(item.Id) && item.StorageArea == AttachmentStorageArea.Vault &&
                item.DeletedAt == null && item.ScanStatus != AttachmentScanStatus.Rejected && item.UploadedById == actor.Id)
            .ToListAsync(cancellationToken);
        if (attachments.Count != attachmentIds.Count)
            throw new UnauthorizedAccessException("One or more issued invoice attachments are not available to the current user.");
        if (await dbContext.InvoiceDocuments.AnyAsync(document => attachmentIds.Contains(document.PrimaryAttachmentId), cancellationToken) ||
            await dbContext.SalesInvoices.AnyAsync(invoice => invoice.IssuedInvoiceAttachmentId.HasValue && attachmentIds.Contains(invoice.IssuedInvoiceAttachmentId.Value), cancellationToken))
            throw new InvalidOperationException("An issued sales invoice attachment is already in use.");

        var batch = new SalesInvoiceIssuanceBatch
        {
            InvoiceApplicationId = application.Id,
            SubmittedById = actor.Id,
            SubmittedByDisplayName = actor.DisplayName,
            ExpectedGrossAmount = application.RequestedAmount
        };
        dbContext.SalesInvoiceIssuanceBatches.Add(batch);
        foreach (var attachment in attachments)
        {
            var extension = Path.GetExtension(attachment.OriginalFileName).ToLowerInvariant();
            if (extension is not (".pdf" or ".ofd"))
                throw new InvalidOperationException("Every issued sales invoice must be a PDF or OFD file.");
            if (attachment.Size is <= 0 or > ExpenseEvidenceFilePolicy.MaximumBytes)
                throw new InvalidOperationException("An issued sales invoice file size is invalid.");
            if (extension == ".ofd")
            {
                var physicalPath = (storageService ?? throw new InvalidOperationException("OFD sales invoice validation requires storage service.")).GetFilePhysicalPath(attachment.StoragePath, isVault: true);
                await using var stream = new FileStream(physicalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                await OfdContainerValidator.ValidateAsync(stream, cancellationToken);
            }

            var document = new InvoiceDocument
            {
                InvoiceApplicationId = application.Id,
                SalesInvoiceIssuanceBatchId = batch.Id,
                PrimaryAttachmentId = attachment.Id,
                FileSha256 = attachment.Sha256,
                Direction = InvoiceDirection.Output,
                Currency = application.Currency,
                DocumentFormat = extension == ".pdf" ? InvoiceDocumentFormat.Pdf : InvoiceDocumentFormat.Ofd,
                ProcessingStatus = InvoiceDocumentProcessingStatus.Queued,
                DuplicateStatus = InvoiceDuplicateStatus.Unknown
            };
            document.ProcessingJob = new DocumentProcessingJob
            {
                Status = DocumentProcessingJobStatus.Pending,
                ProcessorVersion = "invoice-ocr-v1"
            };
            dbContext.InvoiceDocuments.Add(document);
        }
        application.IssuedInvoiceBatchSubmittedAt = DateTime.UtcNow;
        application.IssuedInvoiceBatchSubmittedById = actor.Id;
        application.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoiceApplication", application.Id.ToString(), "IssuedSalesInvoiceBatchQueuedForOcr", actor, metadata: new
        {
            batch.Id,
            batch.ExpectedGrossAmount,
            AttachmentCount = attachments.Count,
            AttachmentIds = attachments.Select(attachment => attachment.Id)
        });
        outboxService.Enqueue("IssuedSalesInvoiceBatchQueuedForOcr", new { ApplicationId = application.Id, batch.Id, AttachmentCount = attachments.Count });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return batch;
    }

    public async Task<InvoiceDocument> QueueIssuedSalesInvoiceForRecognitionAsync(
        Guid applicationId,
        Guid attachmentId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var batch = await QueueIssuedSalesInvoiceBatchForRecognitionAsync(applicationId, [attachmentId], actor, cancellationToken);
        return await dbContext.InvoiceDocuments.SingleAsync(document => document.SalesInvoiceIssuanceBatchId == batch.Id, cancellationToken);
    }

    public async Task<SalesInvoice> RecordRecognizedSalesInvoiceAsync(
        Guid invoiceDocumentId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var batchDocument = await dbContext.InvoiceDocuments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == invoiceDocumentId, cancellationToken)
            ?? throw new KeyNotFoundException("Issued sales invoice document not found.");
        if (batchDocument.SalesInvoiceIssuanceBatchId.HasValue)
        {
            var invoices = await FinalizeRecognizedSalesInvoiceBatchAsync(batchDocument.SalesInvoiceIssuanceBatchId.Value, cancellationToken);
            var finalizedInvoice = invoices.SingleOrDefault(item => item.IssuedInvoiceDocumentId == invoiceDocumentId);
            if (finalizedInvoice == null)
                throw new InvalidOperationException("The issued sales invoice batch is not ready for financial registration.");
            return finalizedInvoice;
        }

        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        var document = await dbContext.InvoiceDocuments
            .Include(item => item.PrimaryAttachment)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.InvoicePlans)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.SellerCompanyEntity)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.Customer)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesInvoices)
            .SingleOrDefaultAsync(item => item.Id == invoiceDocumentId, cancellationToken)
            ?? throw new KeyNotFoundException("Issued sales invoice document not found.");
        var application = document.InvoiceApplication ?? throw new InvalidOperationException("The issued invoice document is not linked to an invoice application.");
        var contract = application.SalesContract ?? throw new InvalidOperationException("The sales contract is unavailable.");
        if (document.Direction != InvoiceDirection.Output ||
            document.VerificationStatus != InvoiceVerificationStatus.MachineConfirmed ||
            document.ProcessingStatus != InvoiceDocumentProcessingStatus.Confirmed ||
            document.DuplicateStatus != InvoiceDuplicateStatus.Clear ||
            !string.Equals(document.ConfirmedFileSha256, document.FileSha256, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(document.IdentityFingerprint) ||
            string.IsNullOrWhiteSpace(document.InvoiceNumber) ||
            !document.IssueDate.HasValue || !document.NetAmount.HasValue || !document.TaxAmount.HasValue ||
            !document.TaxRate.HasValue || !document.GrossAmount.HasValue ||
            document.PrimaryAttachment is null || document.PrimaryAttachment.DeletedAt.HasValue)
            throw new InvalidOperationException("The issued sales invoice OCR result is not complete and confirmed.");
        if (application.BusinessStatus is not (InvoiceApplicationBusinessStatus.Approved or InvoiceApplicationBusinessStatus.PartiallyIssued))
            throw new InvalidOperationException("Only approved applications can record OCR-confirmed sales invoices.");
        if (document.PrimaryAttachment.UploadedById != actor.Id)
            throw new UnauthorizedAccessException("Only the user who submitted the issued invoice file can finalize its OCR result.");
        if (!string.Equals(document.Currency, application.Currency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The issued sales invoice currency does not match the invoice application.");
        var sellerTaxId = contract.SellerCompanyEntity?.EntityCode;
        if (CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(sellerTaxId) &&
            !string.Equals(NormalizeCompact(document.SellerTaxIdentifier), NormalizeCompact(sellerTaxId!), StringComparison.Ordinal))
            throw new InvalidOperationException("The issued sales invoice seller tax identifier does not match the seller company entity.");
        var buyerTaxId = contract.Customer?.TaxIdentifier;
        if (CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(buyerTaxId) &&
            !string.Equals(NormalizeCompact(document.BuyerTaxIdentifier), NormalizeCompact(buyerTaxId!), StringComparison.Ordinal))
            throw new InvalidOperationException("The issued sales invoice buyer tax identifier does not match the contract customer.");
        var decimalPlaces = await currencyService.GetDecimalPlacesAsync(application.Currency, cancellationToken);
        var grossAmount = document.GrossAmount.Value;
        await currencyService.ValidateAmountScaleAsync(application.Currency, grossAmount, "Issued invoice gross amount", cancellationToken: cancellationToken);
        var (expectedNetAmount, expectedTaxAmount) = SplitGrossAmount(grossAmount, contract.TaxRate, decimalPlaces);
        if (document.NetAmount.Value + document.TaxAmount.Value != grossAmount ||
            document.NetAmount.Value != expectedNetAmount || document.TaxAmount.Value != expectedTaxAmount ||
            document.TaxRate.Value != contract.TaxRate)
            throw new InvalidOperationException("The issued sales invoice tax amounts or tax rate do not match the sales contract.");
        var existing = await dbContext.SalesInvoices.SingleOrDefaultAsync(invoice => invoice.IssuedInvoiceDocumentId == document.Id, cancellationToken);
        if (existing != null) return existing;
        if (await dbContext.SalesInvoices.AnyAsync(invoice =>
                invoice.SellerCompanyEntityId == contract.SellerCompanyEntityId &&
                invoice.InvoiceNo == document.InvoiceNumber,
                cancellationToken))
            throw new InvalidOperationException("The issued sales invoice number is already recorded for this seller.");
        var issued = application.SalesInvoices.Where(invoice => invoice.Status == SalesInvoiceStatus.Issued).Sum(invoice => invoice.GrossAmount);
        if (issued + grossAmount > application.RequestedAmount)
            throw new InvalidOperationException("The OCR-recognized invoice amount exceeds the approved application balance.");
        await TouchFinancialVersionAsync(contract, cancellationToken);
        var dueDate = application.InvoicePlan?.ExpectedReceiptDate is { } expectedReceiptDate && expectedReceiptDate >= document.IssueDate.Value.Date
            ? expectedReceiptDate
            : document.IssueDate.Value.Date;
        var invoice = new SalesInvoice
        {
            InvoiceNo = document.InvoiceNumber,
            SalesContractId = application.SalesContractId,
            InvoiceApplicationId = application.Id,
            SellerCompanyEntityId = contract.SellerCompanyEntityId,
            CustomerId = contract.CustomerId,
            InvoiceDate = document.IssueDate.Value.Date,
            DueDate = dueDate,
            Currency = application.Currency,
            NetAmount = document.NetAmount.Value,
            TaxAmount = document.TaxAmount.Value,
            GrossAmount = grossAmount,
            IssuedInvoiceAttachmentId = document.PrimaryAttachmentId,
            IssuedInvoiceDocumentId = document.Id,
            IssuedById = actor.Id
        };
        invoice.Receivable = new Receivable
        {
            ProjectId = contract.ProjectId,
            CustomerId = contract.CustomerId,
            Currency = application.Currency,
            OriginalAmount = grossAmount,
            DueDate = dueDate
        };
        application.SalesInvoices.Add(invoice);
        dbContext.SalesInvoices.Add(invoice);
        dbContext.AttachmentLinks.Add(new AttachmentLink
        {
            AttachmentId = document.PrimaryAttachmentId,
            OwnerType = AttachmentOwnerType.SalesInvoice,
            OwnerId = invoice.Id.ToString(),
            Category = AttachmentCategory.Invoice,
            CreatedById = actor.Id,
            CreatedByDisplayName = actor.DisplayName
        });
        var newIssued = issued + grossAmount;
        application.BusinessStatus = newIssued == application.RequestedAmount
            ? InvoiceApplicationBusinessStatus.Issued
            : InvoiceApplicationBusinessStatus.PartiallyIssued;
        if (application.InvoicePlan != null)
        {
            await RecalculatePlanStatusAsync(
                application.InvoicePlan,
                application.Id,
                application.BusinessStatus,
                additionalIssuedAmount: grossAmount,
                cancellationToken: cancellationToken);
        }
        application.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoiceApplication", application.Id.ToString(), "SalesInvoiceRecordedFromOcr", actor, metadata: new
        {
            invoice.Id,
            invoice.InvoiceNo,
            invoice.IssuedInvoiceDocumentId,
            invoice.IssuedInvoiceAttachmentId,
            invoice.GrossAmount,
            invoice.NetAmount,
            invoice.TaxAmount,
            invoice.DueDate
        });
        outboxService.Enqueue("SalesInvoiceIssued", new
        {
            InvoiceId = invoice.Id,
            invoice.InvoiceNo,
            ApplicationId = application.Id,
            invoice.GrossAmount,
            invoice.NetAmount,
            invoice.TaxAmount,
            Source = "OcrConfirmedIssuedInvoice"
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return invoice;
    }

    public async Task<IReadOnlyList<SalesInvoice>> FinalizeRecognizedSalesInvoiceBatchAsync(
        Guid batchId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        var batch = await dbContext.SalesInvoiceIssuanceBatches
            .Include(item => item.SubmittedBy)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesInvoices)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.InvoicePlan)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.InvoicePlans)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.SellerCompanyEntity)
            .Include(item => item.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.Customer)
            .Include(item => item.Documents).ThenInclude(document => document.PrimaryAttachment)
            .SingleOrDefaultAsync(item => item.Id == batchId, cancellationToken)
            ?? throw new KeyNotFoundException("Issued sales invoice batch not found.");
        var application = batch.InvoiceApplication ?? throw new InvalidOperationException("The issued invoice batch is not linked to an application.");
        var contract = application.SalesContract ?? throw new InvalidOperationException("The sales contract is unavailable.");
        if (batch.Status == SalesInvoiceIssuanceBatchStatus.Issued)
            return await dbContext.SalesInvoices.Where(invoice => invoice.InvoiceApplicationId == application.Id)
                .OrderBy(invoice => invoice.CreationTime).ToListAsync(cancellationToken);

        var documents = batch.Documents.OrderBy(document => document.CreationTime).ToList();
        if (batch.Status == SalesInvoiceIssuanceBatchStatus.NeedsReview &&
            documents.All(document => document.ProcessingStatus is not (InvoiceDocumentProcessingStatus.Queued or InvoiceDocumentProcessingStatus.Processing)))
            return [];
        if (documents.Count == 0)
        {
            await MarkSalesInvoiceBatchNeedsReviewAsync(batch, "IssuedInvoiceBatchContainsNoDocuments", cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return [];
        }
        if (documents.Any(document => document.ProcessingStatus is InvoiceDocumentProcessingStatus.Queued or InvoiceDocumentProcessingStatus.Processing))
        {
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return [];
        }
        if (documents.Any(document => document.Direction != InvoiceDirection.Output ||
                                     document.VerificationStatus != InvoiceVerificationStatus.MachineConfirmed ||
                                     document.ProcessingStatus != InvoiceDocumentProcessingStatus.Confirmed ||
                                     document.DuplicateStatus != InvoiceDuplicateStatus.Clear ||
                                     !string.Equals(document.ConfirmedFileSha256, document.FileSha256, StringComparison.Ordinal) ||
                                     string.IsNullOrWhiteSpace(document.IdentityFingerprint) ||
                                     string.IsNullOrWhiteSpace(document.InvoiceNumber) ||
                                     !document.IssueDate.HasValue || !document.NetAmount.HasValue || !document.TaxAmount.HasValue ||
                                     !document.TaxRate.HasValue || !document.GrossAmount.HasValue ||
                                     document.PrimaryAttachment is null || document.PrimaryAttachment.DeletedAt.HasValue))
        {
            await MarkSalesInvoiceBatchNeedsReviewAsync(batch, "IssuedInvoiceBatchOcrVerificationFailed", cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return [];
        }
        if (application.BusinessStatus != InvoiceApplicationBusinessStatus.Approved || application.SalesInvoices.Any())
        {
            await MarkSalesInvoiceBatchNeedsReviewAsync(batch, "IssuedInvoiceApplicationNoLongerApproved", cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return [];
        }

        var sellerTaxId = contract.SellerCompanyEntity?.EntityCode;
        var buyerTaxId = contract.Customer?.TaxIdentifier;
        if (documents.Any(document =>
                !string.Equals(document.Currency, application.Currency, StringComparison.OrdinalIgnoreCase) ||
                (CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(sellerTaxId) &&
                 !string.Equals(NormalizeCompact(document.SellerTaxIdentifier), NormalizeCompact(sellerTaxId!), StringComparison.Ordinal)) ||
                (CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(buyerTaxId) &&
                 !string.Equals(NormalizeCompact(document.BuyerTaxIdentifier), NormalizeCompact(buyerTaxId!), StringComparison.Ordinal))))
        {
            await MarkSalesInvoiceBatchNeedsReviewAsync(batch, "IssuedInvoiceBatchPartyOrCurrencyMismatch", cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return [];
        }

        var decimalPlaces = await currencyService.GetDecimalPlacesAsync(application.Currency, cancellationToken);
        foreach (var document in documents)
        {
            var grossAmount = document.GrossAmount!.Value;
            await currencyService.ValidateAmountScaleAsync(application.Currency, grossAmount, "Issued invoice gross amount", cancellationToken: cancellationToken);
            var (expectedNetAmount, expectedTaxAmount) = SplitGrossAmount(grossAmount, contract.TaxRate, decimalPlaces);
            if (document.NetAmount!.Value + document.TaxAmount!.Value != grossAmount ||
                document.NetAmount.Value != expectedNetAmount || document.TaxAmount.Value != expectedTaxAmount ||
                document.TaxRate!.Value != contract.TaxRate)
            {
                await MarkSalesInvoiceBatchNeedsReviewAsync(batch, "IssuedInvoiceBatchTaxAmountsOrRateMismatch", cancellationToken);
                if (transaction != null) await transaction.CommitAsync(cancellationToken);
                return [];
            }
        }

        var recognizedGrossAmount = documents.Sum(document => document.GrossAmount!.Value);
        batch.RecognizedGrossAmount = recognizedGrossAmount;
        if (recognizedGrossAmount != batch.ExpectedGrossAmount || recognizedGrossAmount != application.RequestedAmount)
        {
            await MarkSalesInvoiceBatchNeedsReviewAsync(batch, "IssuedInvoiceBatchAmountDoesNotExactlyMatchApplication", cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return [];
        }
        if (documents.Select(document => NormalizeCompact(document.InvoiceNumber)).Distinct().Count() != documents.Count ||
            await dbContext.SalesInvoices.AnyAsync(invoice => invoice.SellerCompanyEntityId == contract.SellerCompanyEntityId &&
                documents.Select(document => document.InvoiceNumber!).Contains(invoice.InvoiceNo), cancellationToken))
        {
            await MarkSalesInvoiceBatchNeedsReviewAsync(batch, "IssuedInvoiceBatchContainsDuplicateInvoiceNumber", cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return [];
        }

        await TouchFinancialVersionAsync(contract, cancellationToken);
        var invoices = new List<SalesInvoice>();
        foreach (var document in documents)
        {
            var invoiceDate = document.IssueDate!.Value.Date;
            var dueDate = application.InvoicePlan?.ExpectedReceiptDate is { } expectedReceiptDate && expectedReceiptDate >= invoiceDate
                ? expectedReceiptDate
                : invoiceDate;
            var invoice = new SalesInvoice
            {
                InvoiceNo = document.InvoiceNumber!,
                SalesContractId = application.SalesContractId,
                InvoiceApplicationId = application.Id,
                SellerCompanyEntityId = contract.SellerCompanyEntityId,
                CustomerId = contract.CustomerId,
                InvoiceDate = invoiceDate,
                DueDate = dueDate,
                Currency = application.Currency,
                NetAmount = document.NetAmount!.Value,
                TaxAmount = document.TaxAmount!.Value,
                GrossAmount = document.GrossAmount!.Value,
                IssuedInvoiceAttachmentId = document.PrimaryAttachmentId,
                IssuedInvoiceDocumentId = document.Id,
                IssuedById = batch.SubmittedById,
                Receivable = new Receivable
                {
                    ProjectId = contract.ProjectId,
                    CustomerId = contract.CustomerId,
                    Currency = application.Currency,
                    OriginalAmount = document.GrossAmount.Value,
                    DueDate = dueDate
                }
            };
            dbContext.SalesInvoices.Add(invoice);
            dbContext.AttachmentLinks.Add(new AttachmentLink
            {
                AttachmentId = document.PrimaryAttachmentId,
                OwnerType = AttachmentOwnerType.SalesInvoice,
                OwnerId = invoice.Id.ToString(),
                Category = AttachmentCategory.Invoice,
                CreatedById = batch.SubmittedById,
                CreatedByDisplayName = batch.SubmittedByDisplayName
            });
            invoices.Add(invoice);
        }
        application.BusinessStatus = InvoiceApplicationBusinessStatus.Issued;
        application.IssuedInvoiceAcknowledgedAt = null;
        application.IssuedInvoiceAcknowledgedById = null;
        application.UpdateTime = DateTime.UtcNow;
        batch.Status = SalesInvoiceIssuanceBatchStatus.Issued;
        batch.FailureReason = null;
        batch.FinalizedAt = DateTime.UtcNow;
        if (application.InvoicePlan != null)
        {
            await RecalculatePlanStatusAsync(application.InvoicePlan, application.Id, application.BusinessStatus,
                additionalIssuedAmount: recognizedGrossAmount, cancellationToken: cancellationToken);
        }
        auditService.Append("InvoiceApplication", application.Id.ToString(), "SalesInvoiceBatchRecordedFromOcr", batch.SubmittedBy, metadata: new
        {
            batch.Id,
            InvoiceCount = invoices.Count,
            batch.ExpectedGrossAmount,
            batch.RecognizedGrossAmount,
            InvoiceDocumentIds = documents.Select(document => document.Id),
            SalesInvoiceIds = invoices.Select(invoice => invoice.Id)
        });
        outboxService.Enqueue("SalesInvoiceBatchIssued", new
        {
            batch.Id,
            ApplicationId = application.Id,
            InvoiceCount = invoices.Count,
            batch.RecognizedGrossAmount,
            ApplicantId = application.ApplicantId,
            RequiresApplicantAcknowledgement = true
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return invoices;
    }

    public async Task AcknowledgeIssuedInvoiceAsync(Guid applicationId, User applicant, CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        var application = await dbContext.InvoiceApplications.SingleOrDefaultAsync(item => item.Id == applicationId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice application not found.");
        if (application.ApplicantId != applicant.Id)
            throw new UnauthorizedAccessException("Only the invoice application applicant can acknowledge the issued invoice result.");
        if (application.BusinessStatus != InvoiceApplicationBusinessStatus.Issued)
            throw new InvalidOperationException("Only a fully issued invoice application can be acknowledged.");
        if (!application.IssuedInvoiceAcknowledgedAt.HasValue)
        {
            application.IssuedInvoiceAcknowledgedAt = DateTime.UtcNow;
            application.IssuedInvoiceAcknowledgedById = applicant.Id;
            application.UpdateTime = DateTime.UtcNow;
            auditService.Append("InvoiceApplication", application.Id.ToString(), "IssuedInvoiceAcknowledgedByApplicant", applicant);
            outboxService.Enqueue("IssuedInvoiceAcknowledgedByApplicant", new { ApplicationId = application.Id, application.ApplicationNo, ApplicantId = applicant.Id });
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task OperationallyRemoveIssuedInvoiceEvidenceAsync(
        Guid applicationId,
        Guid invoiceDocumentId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginAggregateTransactionAsync(cancellationToken);
        var document = await dbContext.InvoiceDocuments.SingleOrDefaultAsync(item =>
                item.Id == invoiceDocumentId && item.InvoiceApplicationId == applicationId && item.Direction == InvoiceDirection.Output,
            cancellationToken) ?? throw new KeyNotFoundException("Issued sales invoice evidence not found.");
        if (document.OperationallyRemovedAt.HasValue) return;
        if (document.SalesInvoiceIssuanceBatchId.HasValue)
            throw new InvalidOperationException("A submitted invoice batch cannot be changed. Create a new invoice application for a corrected batch.");
        if (document.ProcessingStatus is not (InvoiceDocumentProcessingStatus.NeedsReview or InvoiceDocumentProcessingStatus.Failed))
            throw new InvalidOperationException("Only OCR-rejected issued invoice evidence can be operationally removed.");
        if (await dbContext.SalesInvoices.AnyAsync(invoice => invoice.IssuedInvoiceDocumentId == invoiceDocumentId, cancellationToken))
            throw new InvalidOperationException("Issued invoice evidence that created a sales invoice cannot be operationally removed.");

        document.OperationallyRemovedAt = DateTime.UtcNow;
        document.OperationallyRemovedById = actor.Id;
        document.OperationalRemovalReason = "OcrRejectedIssuedInvoiceEvidence";
        document.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoiceDocument", document.Id.ToString(), "IssuedSalesInvoiceEvidenceOperationallyRemoved", actor, metadata: new
        {
            ApplicationId = applicationId,
            document.ProcessingStatus,
            document.OperationalRemovalReason
        });
        outboxService.Enqueue("IssuedSalesInvoiceEvidenceOperationallyRemoved", new { ApplicationId = applicationId, InvoiceDocumentId = document.Id });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task MarkSalesInvoiceBatchNeedsReviewAsync(
        SalesInvoiceIssuanceBatch batch,
        string reason,
        CancellationToken cancellationToken)
    {
        batch.Status = SalesInvoiceIssuanceBatchStatus.NeedsReview;
        batch.FailureReason = reason;
        batch.FinalizedAt = DateTime.UtcNow;
        batch.RecognizedGrossAmount = batch.Documents
            .Where(document => document.GrossAmount.HasValue)
            .Sum(document => document.GrossAmount!.Value);
        auditService.Append("InvoiceApplication", batch.InvoiceApplicationId.ToString(), "SalesInvoiceBatchNeedsReview", batch.SubmittedBy, metadata: new { batch.Id, batch.FailureReason, batch.RecognizedGrossAmount, batch.ExpectedGrossAmount });
        outboxService.Enqueue("SalesInvoiceBatchNeedsReview", new { batch.Id, ApplicationId = batch.InvoiceApplicationId, batch.FailureReason });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<SalesInvoice> RecordSalesInvoiceAsync(
        Guid applicationId,
        Guid issuedInvoiceAttachmentId,
        string invoiceNo,
        DateTime invoiceDate,
        DateTime dueDate,
        decimal grossAmount,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var application = await dbContext.InvoiceApplications
            .Include(item => item.SalesContract)
            .Include(item => item.InvoicePlan)
            .Include(item => item.SalesInvoices)
            .SingleOrDefaultAsync(item => item.Id == applicationId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice application not found.");
        if (application.BusinessStatus is not (InvoiceApplicationBusinessStatus.Approved or InvoiceApplicationBusinessStatus.PartiallyIssued))
            throw new InvalidOperationException("Only approved applications can be invoiced.");
        var issuedAttachment = await dbContext.Attachments.SingleOrDefaultAsync(attachment =>
            attachment.Id == issuedInvoiceAttachmentId &&
            attachment.StorageArea == AttachmentStorageArea.Vault &&
            attachment.DeletedAt == null &&
            attachment.ScanStatus != AttachmentScanStatus.Rejected,
            cancellationToken) ?? throw new InvalidOperationException("Upload the issued sales invoice before recording it.");
        var extension = Path.GetExtension(issuedAttachment.OriginalFileName);
        if (extension is not ".pdf" and not ".ofd")
            throw new InvalidOperationException("The issued sales invoice must be a PDF or OFD file.");
        if (issuedAttachment.Size is <= 0 or > ExpenseEvidenceFilePolicy.MaximumBytes)
            throw new InvalidOperationException("The issued sales invoice file size is invalid.");
        if (await dbContext.SalesInvoices.AnyAsync(invoice => invoice.IssuedInvoiceAttachmentId == issuedInvoiceAttachmentId, cancellationToken))
            throw new InvalidOperationException("This issued sales invoice attachment is already linked to another sales invoice.");
        if (string.IsNullOrWhiteSpace(invoiceNo) || invoiceNo.Trim().Length > 100)
            throw new InvalidOperationException("Invoice number is required and cannot exceed 100 characters.");
        await currencyService.ValidateAmountScaleAsync(application.Currency, grossAmount, "Invoice gross amount", cancellationToken: cancellationToken);
        var currencyDecimals = await currencyService.GetDecimalPlacesAsync(application.Currency, cancellationToken);
        var taxRate = application.SalesContract!.TaxRate;
        var (netAmount, taxAmount) = SplitGrossAmount(grossAmount, taxRate, currencyDecimals);
        await currencyService.ValidateAmountScaleAsync(application.Currency, netAmount, "Calculated invoice net amount", allowZero: true, cancellationToken: cancellationToken);
        await currencyService.ValidateAmountScaleAsync(application.Currency, taxAmount, "Calculated invoice tax amount", allowZero: true, cancellationToken: cancellationToken);
        if (netAmount < 0 || taxAmount < 0 || netAmount + taxAmount != grossAmount)
            throw new InvalidOperationException("Calculated invoice net amount plus tax must equal the gross amount.");
        if (dueDate.Date < invoiceDate.Date) throw new InvalidOperationException("Due date cannot be earlier than invoice date.");
        var issued = application.SalesInvoices.Where(invoice => invoice.Status == SalesInvoiceStatus.Issued).Sum(invoice => invoice.GrossAmount);
        if (issued + grossAmount > application.RequestedAmount)
            throw new InvalidOperationException("Invoice amount exceeds the approved application balance.");
        await TouchFinancialVersionAsync(application.SalesContract, cancellationToken);

        var invoice = new SalesInvoice
        {
            InvoiceNo = invoiceNo.Trim().ToUpperInvariant(),
            SalesContractId = application.SalesContractId,
            InvoiceApplicationId = application.Id,
            SellerCompanyEntityId = application.SalesContract.SellerCompanyEntityId,
            CustomerId = application.SalesContract.CustomerId,
            InvoiceDate = invoiceDate.Date,
            DueDate = dueDate.Date,
            Currency = application.Currency,
            NetAmount = netAmount,
            TaxAmount = taxAmount,
            GrossAmount = grossAmount,
            IssuedInvoiceAttachmentId = issuedInvoiceAttachmentId,
            IssuedById = actor.Id
        };
        invoice.Receivable = new Receivable
        {
            ProjectId = application.SalesContract.ProjectId,
            CustomerId = application.SalesContract.CustomerId,
            Currency = application.Currency,
            OriginalAmount = grossAmount,
            DueDate = dueDate.Date
        };
        application.SalesInvoices.Add(invoice);
        dbContext.SalesInvoices.Add(invoice);
        var newIssued = issued + grossAmount;
        application.BusinessStatus = newIssued == application.RequestedAmount
            ? InvoiceApplicationBusinessStatus.Issued
            : InvoiceApplicationBusinessStatus.PartiallyIssued;
        if (application.InvoicePlan != null)
        {
            await RecalculatePlanStatusAsync(
                application.InvoicePlan,
                application.Id,
                application.BusinessStatus,
                additionalIssuedAmount: grossAmount,
                cancellationToken: cancellationToken);
        }
        application.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoiceApplication", application.Id.ToString(), "SalesInvoiceRecorded", actor, metadata: new
        {
            invoice.Id,
            invoice.InvoiceNo,
            invoice.IssuedInvoiceAttachmentId,
            IssuedInvoiceFileName = issuedAttachment.OriginalFileName,
            invoice.GrossAmount,
            invoice.NetAmount,
            invoice.TaxAmount,
            TaxRate = taxRate,
            CurrencyDecimalPlaces = currencyDecimals,
            invoice.DueDate
        });
        outboxService.Enqueue("SalesInvoiceIssued", new
        {
            InvoiceId = invoice.Id,
            invoice.InvoiceNo,
            ApplicationId = application.Id,
            invoice.GrossAmount,
            invoice.NetAmount,
            invoice.TaxAmount,
            TaxRate = taxRate,
            CurrencyDecimalPlaces = currencyDecimals
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return invoice;
    }

    public async Task<decimal> ContractAvailableAmountAsync(Guid contractId, Guid? excludingApplicationId = null, CancellationToken cancellationToken = default)
    {
        var contractValues = await dbContext.SalesContracts.Where(contract => contract.Id == contractId)
            .Select(contract => new { contract.ContractAmount, contract.TaxRate, contract.TaxIncluded, contract.Currency })
            .SingleAsync(cancellationToken);
        var currencyDecimalPlaces = await currencyService.GetDecimalPlacesAsync(contractValues.Currency, cancellationToken);
        var amount = GetBillingLimit(
            contractValues.ContractAmount,
            contractValues.TaxRate,
            contractValues.TaxIncluded,
            currencyDecimalPlaces);
        var issued = await dbContext.SalesInvoices.Where(invoice => invoice.SalesContractId == contractId && invoice.Status == SalesInvoiceStatus.Issued)
            .SumAsync(invoice => invoice.GrossAmount, cancellationToken);
        var reserved = await dbContext.InvoiceApplications.Where(application =>
                application.SalesContractId == contractId &&
                application.Id != excludingApplicationId &&
                ReservedApplicationStatuses.Contains(application.BusinessStatus))
            .SumAsync(application => application.RequestedAmount - application.SalesInvoices
                .Where(invoice => invoice.Status == SalesInvoiceStatus.Issued).Sum(invoice => invoice.GrossAmount), cancellationToken);
        return amount - issued - reserved;
    }

    private async Task<decimal> PlanAvailableAmountAsync(long planId, Guid? excludingApplicationId, CancellationToken cancellationToken)
    {
        var amount = await dbContext.InvoicePlans.Where(plan => plan.Id == planId).Select(plan => plan.PlannedAmount).SingleAsync(cancellationToken);
        var issued = await dbContext.SalesInvoices.Where(invoice =>
                invoice.Status == SalesInvoiceStatus.Issued && invoice.InvoiceApplication!.InvoicePlanId == planId)
            .SumAsync(invoice => invoice.GrossAmount, cancellationToken);
        var reserved = await dbContext.InvoiceApplications.Where(application =>
                application.InvoicePlanId == planId && application.Id != excludingApplicationId &&
                ReservedApplicationStatuses.Contains(application.BusinessStatus))
            .SumAsync(application => application.RequestedAmount - application.SalesInvoices
                .Where(invoice => invoice.Status == SalesInvoiceStatus.Issued).Sum(invoice => invoice.GrossAmount), cancellationToken);
        return amount - issued - reserved;
    }

    private async Task RecalculatePlanStatusAsync(
        InvoicePlan plan,
        Guid currentApplicationId,
        InvoiceApplicationBusinessStatus currentStatus,
        decimal additionalIssuedAmount = 0,
        CancellationToken cancellationToken = default)
    {
        var issued = await dbContext.SalesInvoices
            .Where(invoice =>
                invoice.Status == SalesInvoiceStatus.Issued &&
                invoice.InvoiceApplication!.InvoicePlanId == plan.Id)
            .SumAsync(invoice => invoice.GrossAmount, cancellationToken) + additionalIssuedAmount;
        var hasActiveApplication = await dbContext.InvoiceApplications.AnyAsync(application =>
            application.InvoicePlanId == plan.Id &&
            application.Id != currentApplicationId &&
            ReservedApplicationStatuses.Contains(application.BusinessStatus), cancellationToken);
        if (ReservedApplicationStatuses.Contains(currentStatus))
        {
            hasActiveApplication = true;
        }

        plan.Status = issued >= plan.PlannedAmount
            ? InvoicePlanStatus.FullyIssued
            : issued > 0
                ? InvoicePlanStatus.PartiallyIssued
                : hasActiveApplication
                    ? InvoicePlanStatus.ApplicationInProgress
                    : InvoicePlanStatus.Ready;
    }

    private async Task ValidateContractPlanNodesForActivationAsync(
        SalesContract contract,
        CancellationToken cancellationToken)
    {
        var nodes = await dbContext.ProjectNodes.AsNoTracking()
            .Where(node => node.ProjectId == contract.ProjectId)
            .Select(node => new { node.Id, node.Status })
            .ToListAsync(cancellationToken);
        var effectiveNodeIds = nodes
            .Where(node => IsEffectiveNodeStatus(node.Status))
            .Select(node => node.Id)
            .ToHashSet();
        if (effectiveNodeIds.Count > 0 && contract.InvoicePlans.Any(plan => !plan.ProjectNodeId.HasValue))
            throw new InvalidOperationException("Every invoice plan must be linked to an effective project node before activation.");
        if (contract.InvoicePlans.Any(plan => plan.ProjectNodeId.HasValue && !effectiveNodeIds.Contains(plan.ProjectNodeId.Value)))
            throw new InvalidOperationException("Every linked invoice plan node must belong to this project and must not be cancelled or skipped.");
        if (contract.InvoicePlans.Where(plan => plan.ProjectNodeId.HasValue)
            .GroupBy(plan => plan.ProjectNodeId).Any(group => group.Count() > 1))
            throw new InvalidOperationException("Each effective project node can be linked to only one invoice plan. Correct duplicate links before activation.");
    }

    private async Task ValidatePlanAmountAsync(
        SalesContract contract,
        decimal plannedAmount,
        long? excludingPlanId,
        CancellationToken cancellationToken)
    {
        var otherTotal = await dbContext.InvoicePlans
            .Where(plan => plan.SalesContractId == contract.Id && plan.Id != excludingPlanId)
            .SumAsync(plan => plan.PlannedAmount, cancellationToken);
        var currencyDecimalPlaces = await currencyService.GetDecimalPlacesAsync(contract.Currency, cancellationToken);
        var billingLimit = GetBillingLimit(contract.ContractAmount, contract.TaxRate, contract.TaxIncluded, currencyDecimalPlaces);
        if (plannedAmount <= 0 || otherTotal + plannedAmount > billingLimit)
            throw new InvalidOperationException("Invoice plan total cannot exceed the tax-inclusive billing limit.");
    }

    private async Task ValidateProjectNodeAsync(
        SalesContract contract,
        int? projectNodeId,
        long? excludingPlanId,
        CancellationToken cancellationToken)
    {
        var effectiveNodes = dbContext.ProjectNodes.AsNoTracking().Where(node =>
            node.ProjectId == contract.ProjectId &&
            node.Status != ProjectNodeStatus.Cancelled &&
            node.Status != ProjectNodeStatus.Skipped);
        var hasEffectiveNodes = await effectiveNodes.AnyAsync(cancellationToken);
        if (!projectNodeId.HasValue)
        {
            if (hasEffectiveNodes)
                throw new InvalidOperationException("Select an effective project node for the invoice plan.");
            return;
        }
        if (!await effectiveNodes.AnyAsync(node => node.Id == projectNodeId.Value, cancellationToken))
            throw new InvalidOperationException("Select an effective project node from this contract's project.");
        if (await dbContext.InvoicePlans.AnyAsync(plan =>
                plan.SalesContractId == contract.Id &&
                plan.Id != excludingPlanId &&
                plan.ProjectNodeId == projectNodeId.Value,
                cancellationToken))
            throw new InvalidOperationException("This project node is already linked to another invoice plan in the contract.");
    }

    private static void RequireDraftContract(SalesContract contract)
    {
        if (contract.Status != SalesContractStatus.Draft)
            throw new InvalidOperationException("Invoice plans can only be edited while the contract is a draft.");
    }

    private static void ValidatePlanTextAndDates(
        string stageName,
        string? triggerDescription,
        DateTime plannedInvoiceDate,
        DateTime? expectedReceiptDate)
    {
        if (string.IsNullOrWhiteSpace(stageName) || stageName.Trim().Length > 200)
            throw new InvalidOperationException("Stage name is required and cannot exceed 200 characters.");
        if (triggerDescription?.Trim().Length > 500)
            throw new InvalidOperationException("Trigger description cannot exceed 500 characters.");
        if (expectedReceiptDate.HasValue && expectedReceiptDate.Value.Date < plannedInvoiceDate.Date)
            throw new InvalidOperationException("Expected receipt date cannot be earlier than planned invoice date.");
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static object PlanSnapshot(InvoicePlan plan) => new
    {
        plan.Id,
        plan.SalesContractId,
        plan.Sequence,
        plan.StageName,
        plan.ProjectNodeId,
        plan.PlannedAmount,
        plan.PlannedInvoiceDate,
        plan.ExpectedReceiptDate,
        plan.TriggerDescription,
        plan.Status,
        plan.Version
    };

    public static bool IsEffectiveNodeStatus(ProjectNodeStatus status) =>
        status is not (ProjectNodeStatus.Cancelled or ProjectNodeStatus.Skipped);

    public static decimal GetBillingLimit(
        decimal contractAmount,
        decimal taxRate,
        bool taxIncluded,
        int currencyDecimalPlaces = 4) =>
        taxIncluded
            ? contractAmount
            : decimal.Round(contractAmount * (1 + taxRate), currencyDecimalPlaces, MidpointRounding.AwayFromZero);

    private static (decimal NetAmount, decimal TaxAmount) SplitGrossAmount(decimal grossAmount, decimal taxRate, int decimalPlaces = 4)
    {
        if (taxRate == 0)
        {
            return (grossAmount, 0);
        }
        var netAmount = decimal.Round(grossAmount / (1 + taxRate), decimalPlaces, MidpointRounding.AwayFromZero);
        return (netAmount, grossAmount - netAmount);
    }

    private static string NormalizeCompact(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : new string(value.Normalize(System.Text.NormalizationForm.FormKC)
                .Where(char.IsLetterOrDigit)
                .Select(char.ToUpperInvariant)
                .ToArray());

    private async Task<int> GetContractProjectIdAsync(Guid contractId, CancellationToken cancellationToken) =>
        await dbContext.SalesContracts.AsNoTracking()
            .Where(item => item.Id == contractId)
            .Select(item => (int?)item.ProjectId)
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new KeyNotFoundException("Sales contract not found.");

    private async Task LockProjectBillingAggregateAsync(int projectId, CancellationToken cancellationToken)
    {
        await _projectNodePolicyService.LockProjectAsync(projectId, cancellationToken);
        await _projectNodePolicyService.LockBillingReferencesAsync(projectId, cancellationToken);
    }

    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginAggregateTransactionAsync(
        CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational() || dbContext.Database.CurrentTransaction != null) return null;
        return await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
    }

    private async Task TouchFinancialVersionAsync(SalesContract contract, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            contract.FinancialVersion++;
            return;
        }

        var expected = contract.FinancialVersion;
        var updated = await dbContext.SalesContracts
            .Where(item => item.Id == contract.Id && item.FinancialVersion == expected)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.FinancialVersion, item => item.FinancialVersion + 1), cancellationToken);
        if (updated != 1) throw new DbUpdateConcurrencyException("The contract balance changed concurrently.");
        var versionProperty = dbContext.Entry(contract).Property(item => item.FinancialVersion);
        versionProperty.CurrentValue = expected + 1;
        versionProperty.OriginalValue = expected + 1;
        versionProperty.IsModified = false;
    }

    private async Task<bool> CanUseProjectAsync(Project project, string userId, CancellationToken cancellationToken) =>
        project.CreatedById == userId ||
        project.ManagerId == userId ||
        await dbContext.ProjectMembers.AnyAsync(member =>
            member.ProjectId == project.Id && member.UserId == userId && member.IsActive,
            cancellationToken);
}
