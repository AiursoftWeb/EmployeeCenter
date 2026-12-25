using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Procurement;

internal static class SupplierPrepaymentProjectApproval
{
    internal static IQueryable<SupplierPrepayment> Actionable(EmployeeCenterDbContext db, string userId)
    {
        var eligibleUser = UnlockedUser(db, userId);
        return db.SupplierPrepayments.AsNoTracking().Where(p =>
            p.Status == SupplierPrepaymentStatus.PendingProjectApproval &&
            p.RequestedById != userId && p.ProjectApprovedById != userId &&
            p.Milestone!.PurchaseContract!.Project!.ManagerId == userId && eligibleUser.Any() &&
            db.SupplierPrepaymentApprovalTasks.Any(t => t.PrepaymentId == p.Id &&
                t.Step == SupplierPrepaymentApprovalStep.ProjectManager && t.AssigneeId == userId && t.Approved == null));
    }

    private static IQueryable<User> UnlockedUser(EmployeeCenterDbContext db, string userId)
    {
        var user = db.Users.AsNoTracking().Where(u => u.Id == userId);
        // SQLite cannot compare DateTimeOffset values in SQL. Read only this user's lockout metadata.
        var lockoutEnd = user.Where(u => u.LockoutEnabled).Select(u => u.LockoutEnd).SingleOrDefault();
        return lockoutEnd > DateTimeOffset.UtcNow ? user.Where(_ => false) : user;
    }
}
