using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public partial class ProcurementService
{
    private async Task AssignContractDutyAsync(PurchaseContract contract, User actor, CancellationToken ct)
    {
        if (!contract.UsesDutyWorkflow || contract.DutyStage is not (ProcurementDutyStage.Procurement or ProcurementDutyStage.Finance or ProcurementDutyStage.AccountsPayable)) return;
        await dbContext.SaveChangesAsync(ct);
        var eligible = await DutyAssignment.ContractActorsAsync(dbContext, contract, ct);
        var owner = eligible.Count == 1 ? eligible[0] : null;
        if (contract.DutyStage == ProcurementDutyStage.AccountsPayable) contract.AccountsPayableOwnerId = owner;
        else contract.ConfirmationAssigneeId = owner;
        auditService.Append("PurchaseContract", contract.Id.ToString(), "DutyAssignmentEvaluated", actor,
            after: new { contract.DutyStage, OwnerId = owner, Outcome = owner != null ? "AutomaticallyAssigned" : eligible.Count == 0 ? "NoEligibleActor" : "ClaimRequired" });
        outboxService.Enqueue("PurchaseContractDutyAssigned", new { contract.Id, contract.DutyStage, OwnerId = owner });
    }

    public async Task ClaimContractDutyAsync(Guid id, long version, User actor, CancellationToken ct = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        var eligible = PurchaseContractAccess.DutyQueue(dbContext, actor.Id)
            .Where(c => c.Id == id && c.Version == version);
        var updated = await eligible.Where(c =>
                c.DutyStage == ProcurementDutyStage.AccountsPayable ? c.AccountsPayableOwnerId == null : c.ConfirmationAssigneeId == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.AccountsPayableOwnerId, c => c.DutyStage == ProcurementDutyStage.AccountsPayable ? actor.Id : c.AccountsPayableOwnerId)
                .SetProperty(c => c.ConfirmationAssigneeId, c => c.DutyStage != ProcurementDutyStage.AccountsPayable ? actor.Id : c.ConfirmationAssigneeId)
                .SetProperty(c => c.UpdateTime, DateTime.UtcNow).SetProperty(c => c.Version, version + 1), ct);
        if (updated != 1) throw new DbUpdateConcurrencyException("The duty is unavailable or already claimed. Reload.");
        var stage = await dbContext.PurchaseContracts.Where(c => c.Id == id).Select(c => c.DutyStage).SingleAsync(ct);
        auditService.Append("PurchaseContract", id.ToString(), "DutyClaimed", actor,
            after: new { DutyStage = stage, OwnerId = actor.Id });
        await dbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task ReviewDutyContractAsync(Guid id, long version, bool approve, string reason, User actor, CancellationToken ct)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        var contract = await PurchaseContractAccess.DutyQueue(dbContext, actor.Id)
            .SingleOrDefaultAsync(c => c.Id == id && c.ConfirmationAssigneeId == actor.Id &&
                c.Status == PurchaseContractStatus.Draft, ct)
            ?? throw new UnauthorizedAccessException("Claim the independent review duty before acting.");
        if (contract.Version != version) throw new DbUpdateConcurrencyException("Contract changed; reload.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new InvalidOperationException("Record the confirmation or return reason.");
        var previousStage = contract.DutyStage;
        if (!approve)
        {
            await projectFinanceService.ReleaseContractAsync(contract, ct);
            contract.DutyStage = ProcurementDutyStage.Returned;
            contract.ConfirmationReturnReason = reason.Trim();
        }
        else
        {
            await projectFinanceService.ReserveContractAsync(contract, ct);
            if (previousStage == ProcurementDutyStage.Procurement)
            {
                contract.ProcurementReviewedById = actor.Id;
                contract.DutyStage = ProcurementDutyStage.Finance;
            }
            else
            {
                contract.FinanceReviewedById = actor.Id;
                contract.OwnerConfirmedAt = DateTime.UtcNow;
                contract.OwnerConfirmedById = actor.Id;
                contract.Status = PurchaseContractStatus.Active;
                contract.DutyStage = ProcurementDutyStage.AccountsPayable;
            }
        }
        contract.ConfirmationAssigneeId = null;
        contract.UpdateTime = DateTime.UtcNow;
        if (approve) await AssignContractDutyAsync(contract, actor, ct);
        auditService.Append("PurchaseContract", id.ToString(), approve ? "DutyApproved" : "DutyReturned", actor,
            after: new { previousStage, contract.DutyStage, Reason = reason.Trim() });
        outboxService.Enqueue("PurchaseContractDutyChanged", new { id, contract.DutyStage, contract.CreatedById });
        await dbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
