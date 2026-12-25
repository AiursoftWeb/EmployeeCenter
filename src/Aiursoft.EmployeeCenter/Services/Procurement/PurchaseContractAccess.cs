using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

public static class PurchaseContractAccess
{
    public static IQueryable<User> WithPermission(EmployeeCenterDbContext db, string permission) =>
        db.Users.Where(user => db.UserClaims.Any(claim => claim.UserId == user.Id &&
            claim.ClaimType == AppPermissions.Type && claim.ClaimValue == permission) ||
            db.UserRoles.Any(role => role.UserId == user.Id && db.RoleClaims.Any(claim =>
                claim.RoleId == role.RoleId && claim.ClaimType == AppPermissions.Type && claim.ClaimValue == permission)));

    public static IQueryable<User> Reviewers(EmployeeCenterDbContext db) =>
        WithPermission(db, AppPermissionNames.CanManagePurchaseContracts);

    // New duty queues must not treat the maintenance role's blanket permissions as business assignment.
    // An administrator explicitly assigned a business role (or user claim) remains eligible.
    public static IQueryable<User> WithExplicitDuty(EmployeeCenterDbContext db, string permission,
        DateTimeOffset now)
    {
        // SQLite cannot order DateTimeOffset values. Read only lockout metadata, then keep duty filtering in SQL.
        var lockedIds = db.Users.AsNoTracking().Where(u => u.LockoutEnabled && u.LockoutEnd != null)
            .Select(u => new { u.Id, u.LockoutEnd }).AsEnumerable()
            .Where(u => u.LockoutEnd > now).Select(u => u.Id).ToArray();
        return db.Users.Where(user => !lockedIds.Contains(user.Id) &&
            (db.UserClaims.Any(claim => claim.UserId == user.Id &&
                claim.ClaimType == AppPermissions.Type && claim.ClaimValue == permission) ||
             db.UserRoles.Any(membership => membership.UserId == user.Id &&
                db.Roles.Any(role => role.Id == membership.RoleId && role.NormalizedName != "ADMINISTRATORS") &&
                db.RoleClaims.Any(claim => claim.RoleId == membership.RoleId &&
                    claim.ClaimType == AppPermissions.Type && claim.ClaimValue == permission))));

    }

    public static IQueryable<PurchaseContract> DutyQueue(EmployeeCenterDbContext db, string userId)
    {
        var now = DateTimeOffset.UtcNow;
        var procurement = WithExplicitDuty(db, AppPermissionNames.CanManagePurchaseContracts, now);
        var finance = WithExplicitDuty(db, AppPermissionNames.CanApprovePayments, now);
        var ap = WithExplicitDuty(db, AppPermissionNames.CanCreatePayments, now);
        var payables = WithExplicitDuty(db, AppPermissionNames.CanViewPayables, now);
        return db.PurchaseContracts.Where(contract => contract.UsesDutyWorkflow &&
            contract.CreatedById != userId && contract.Project!.ManagerId != userId &&
            (contract.ConfirmationAssigneeId == null || contract.ConfirmationAssigneeId == userId) &&
            ((contract.Status == PurchaseContractStatus.Draft && contract.DutyStage == ProcurementDutyStage.Procurement &&
                procurement.Any(u => u.Id == userId)) ||
             (contract.Status == PurchaseContractStatus.Draft && contract.DutyStage == ProcurementDutyStage.Finance &&
                contract.ProcurementReviewedById != userId &&
                finance.Any(u => u.Id == userId)) ||
             (contract.Status == PurchaseContractStatus.Active && contract.DutyStage == ProcurementDutyStage.AccountsPayable &&
                (!db.PurchaseContractPaymentMilestones.Any(m => m.PurchaseContractId == contract.Id) ||
                 db.PurchaseContractPaymentMilestones.Any(m => m.PurchaseContractId == contract.Id && m.PaymentTiming != ContractPaymentTiming.AfterAcceptance &&
                    !db.SupplierPrepayments.Any(p => p.MilestoneId == m.Id))) &&
                (contract.AccountsPayableOwnerId == null || contract.AccountsPayableOwnerId == userId) &&
                contract.ProcurementReviewedById != userId && contract.FinanceReviewedById != userId &&
                ap.Any(u => u.Id == userId) &&
                payables.Any(u => u.Id == userId))));

    }

    public static IQueryable<PurchaseContract> ReadableDutyContracts(EmployeeCenterDbContext db, string userId)
    {
        var duties = DutyQueue(db, userId);
        var finance = WithExplicitDuty(db, AppPermissionNames.CanApprovePayments, DateTimeOffset.UtcNow);
        var cashiers = WithExplicitDuty(db, AppPermissionNames.CanExecutePayments, DateTimeOffset.UtcNow);
        var observers = WithPermission(db, AppPermissionNames.CanViewAllProjects);
        return db.PurchaseContracts.Where(c => c.UsesDutyWorkflow &&
            (observers.Any(u => u.Id == userId) || c.CreatedById == userId || c.Project!.ManagerId == userId ||
             c.ProcurementReviewedById == userId || c.FinanceReviewedById == userId || c.AccountsPayableOwnerId == userId ||
             duties.Any(d => d.Id == c.Id) || db.SupplierPrepayments.Any(p => p.Milestone!.PurchaseContractId == c.Id &&
                (p.RequestedById == userId || p.ProjectApprovedById == userId || p.FinanceApprovedById == userId || p.ExecutedById == userId ||
                 (p.Status == SupplierPrepaymentStatus.Paid && finance.Any(u => u.Id == userId) && db.SupplierAdvanceOffsets.Any(o => o.PrepaymentId == p.Id && o.Status == SupplierAdvanceOffsetStatus.Proposed && o.ProposedById != userId && p.RequestedById != userId)) ||
                 (p.Status == SupplierPrepaymentStatus.PendingFinanceApproval && (p.FinanceOwnerId == null || p.FinanceOwnerId == userId) && p.RequestedById != userId && p.ProjectApprovedById != userId && finance.Any(u => u.Id == userId)) ||
                 (p.Status == SupplierPrepaymentStatus.Approved && (p.CashierOwnerId == null || p.CashierOwnerId == userId) && p.RequestedById != userId && p.ProjectApprovedById != userId && p.FinanceApprovedById != userId && c.ProcurementReviewedById != userId && c.FinanceReviewedById != userId && cashiers.Any(u => u.Id == userId))))));
    }

    public static Task<bool> CanEditAsync(EmployeeCenterDbContext db, PurchaseContract contract, string userId,
        CancellationToken cancellationToken = default) =>
        db.Projects.AnyAsync(project => project.Id == contract.ProjectId && project.ManagerId == userId &&
            contract.CreatedById == userId && WithPermission(db, AppPermissionNames.CanCreatePurchaseContracts)
                .Any(user => user.Id == userId), cancellationToken);
}
