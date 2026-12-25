using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public static class DutyAssignment
{
    // Always ask the canonical queue: permission membership alone is not object eligibility.
    public static async Task<List<string>> EligibleAsync<T>(EmployeeCenterDbContext db, string permission,
        Func<string, IQueryable<T>> queue, CancellationToken ct = default) where T : class
    {
        var candidates = await PurchaseContractAccess.WithExplicitDuty(db, permission, DateTimeOffset.UtcNow)
            .Select(u => u.Id).ToListAsync(ct);
        var eligible = new List<string>();
        foreach (var candidate in candidates)
        {
            if (await queue(candidate).AnyAsync(ct)) eligible.Add(candidate);
            if (eligible.Count == 2) break;
        }
        return eligible;
    }

    public static async Task<string> StatusAsync(EmployeeCenterDbContext db, string type, string id,
        string? owner, List<string> eligible)
    {
        if (owner != null)
        {
            if (!eligible.Contains(owner)) return "Assigned duty is no longer eligible. Contact the duty administrator; approval is blocked.";
            var latest = await db.AuditEntries.AsNoTracking().Where(a => a.TargetType == type && a.TargetId == id &&
                (a.Action == "DutyAssignmentEvaluated" || a.Action == "DutyClaimed" || a.Action == "FinanceDutyClaimed" || a.Action == "CashierDutyClaimed"))
                .OrderByDescending(a => a.Id).Select(a => a.Action).FirstOrDefaultAsync();
            return latest == "DutyAssignmentEvaluated" ? "Automatically assigned to" : "Assigned to";
        }
        return eligible.Count == 0 ? "No eligible duty actor. Configure an independent business duty; administrators are not a fallback."
            : eligible.Count == 1 ? "Existing unclaimed duty. Claim once before acting." : "Multiple eligible duty actors; claim required.";
    }

    public static Task<List<string>> ContractActorsAsync(EmployeeCenterDbContext db, PurchaseContract contract,
        CancellationToken ct = default) => EligibleAsync(db,
        contract.DutyStage == ProcurementDutyStage.Procurement ? AppPermissionNames.CanManagePurchaseContracts :
        contract.DutyStage == ProcurementDutyStage.Finance ? AppPermissionNames.CanApprovePayments : AppPermissionNames.CanCreatePayments,
        user => PurchaseContractAccess.DutyQueue(db, user).Where(c => c.Id == contract.Id), ct);
}
