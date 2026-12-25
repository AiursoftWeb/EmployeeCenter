using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Aiursoft.EmployeeCenter.Controllers;

[ApiController]
[Authorize]
[Route("api/approval-counts")]
public class ApprovalCountsController(
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    ApprovalCountService approvalCountService,
    LegacyCutoverPolicy cutoverPolicy) : ControllerBase
{
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        Response.Headers[HeaderNames.CacheControl] = "no-store, no-cache";
        Response.Headers[HeaderNames.Pragma] = "no-cache";
        Response.Headers[HeaderNames.Expires] = "0";
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        async Task<bool> HasPermissionAsync(string permission) =>
            (await authorizationService.AuthorizeAsync(User, permission)).Succeeded;

        var access = new ApprovalAccess(
            CanApproveBilling: await HasPermissionAsync(AppPermissionNames.CanApproveInvoiceApplications),
            CanApproveExpenses: await HasPermissionAsync(AppPermissionNames.CanApproveReimbursement),
            CanApprovePurchaseOrders: await HasPermissionAsync(AppPermissionNames.CanApprovePurchaseOrders),
            CanApprovePayments: await HasPermissionAsync(AppPermissionNames.CanApprovePayments),
            CanExecutePayments: await HasPermissionAsync(AppPermissionNames.CanExecutePayments),
            CanApproveRequirements: await HasPermissionAsync(AppPermissionNames.CanApproveProjectRequirements),
            CanApproveAnyLeave: await HasPermissionAsync(AppPermissionNames.CanApproveAnyLeave),
            CanApproveLegacyReimbursements: await HasPermissionAsync(AppPermissionNames.CanApproveReimbursement),
            LegacyReimbursementWritesEnabled: await cutoverPolicy.AreWritesEnabledAsync(
                LegacyMigrationSourceKind.Reimbursement),
            CanExecuteProcurement: await HasPermissionAsync(AppPermissionNames.CanExecuteProcurement),
            CanManageAssets: await HasPermissionAsync(AppPermissionNames.CanManageAssets),
            CanRegisterSupplierInvoices: await HasPermissionAsync(AppPermissionNames.CanRegisterSupplierInvoices),
            CanCreatePayments: await HasPermissionAsync(AppPermissionNames.CanCreatePayments),
            CanViewPayables: await HasPermissionAsync(AppPermissionNames.CanViewPayables));
        return Ok(await approvalCountService.GetSnapshotAsync(user.Id, access, cancellationToken));
    }
}
