using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.DocumentViewModels;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
[Route("BusinessAttachments")]
public class BusinessAttachmentsController(
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    StorageService storageService,
    AttachmentService attachmentService) : ControllerBase
{
    [HttpGet("UploadUrl")]
    public async Task<IActionResult> UploadUrl([FromQuery] int maxSizeInMb = 20)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (maxSizeInMb is < 1 or > 100)
        {
            return BadRequest("Business attachment size must be between 1 and 100 MB.");
        }

        return Ok(new
        {
            UploadUrl = storageService.GetUploadUrl(
                $"business-attachments/{user.Id}",
                isVault: true,
                maxSizeInMb: maxSizeInMb,
                allowedExtensions: "pdf jpg jpeg png docx xlsx zip",
                requireAuthenticatedUser: true,
                subjectUserId: user.Id)
        });
    }

    [HttpPost("Register")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register([FromForm] RegisterAttachmentRequest model)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        try
        {
            var attachment = await attachmentService.RegisterExistingAsync(
                model.StoragePath,
                AttachmentStorageArea.Vault,
                model.OriginalFileName,
                model.ContentType,
                user,
                HttpContext.RequestAborted);
            return Ok(new
            {
                attachment.Id,
                attachment.OriginalFileName,
                attachment.Size,
                attachment.Sha256
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (FileNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (DbUpdateException)
        {
            return Conflict("This stored file was registered concurrently.");
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    [HttpPost("{attachmentId:guid}/Link")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Link(Guid attachmentId, [FromForm] LinkAttachmentRequest model)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var access = await BuildAccessContextAsync();
        try
        {
            var link = await attachmentService.LinkAsync(
                attachmentId,
                model.OwnerType,
                model.OwnerId,
                model.Category,
                user,
                access,
                HttpContext.RequestAborted);
            return Ok(new { link.Id, link.AttachmentId, link.OwnerType, link.OwnerId, link.Category });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (DbUpdateException)
        {
            return Conflict("This attachment was linked concurrently.");
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("{attachmentId:guid}/{ownerType}/{ownerId}/DownloadUrl")]
    public async Task<IActionResult> DownloadUrl(
        Guid attachmentId,
        AttachmentOwnerType ownerType,
        string ownerId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var access = await BuildAccessContextAsync();
        try
        {
            var url = await attachmentService.GetAuthorizedDownloadUrlAsync(
                attachmentId,
                ownerType,
                ownerId,
                user,
                access,
                HttpContext.RequestAborted);
            return Ok(new { DownloadUrl = url });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
    }

    private async Task<AttachmentAccessContext> BuildAccessContextAsync() => new(
        CanViewAllProjects: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded,
        CanAdministerProjects: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAdministerProjects)).Succeeded,
        CanManageCustomers: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageCustomers)).Succeeded,
        CanApproveRequirements: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveProjectRequirements)).Succeeded,
        CanApproveExpenseClaims: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveReimbursement)).Succeeded,
        CanExecutePayments: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanExecutePayments)).Succeeded,
        CanManageSalesContracts: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageSalesContracts)).Succeeded,
        CanApproveInvoiceApplications: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveInvoiceApplications)).Succeeded,
        CanIssueSalesInvoices: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanIssueSalesInvoices)).Succeeded,
        CanManagePurchaseContracts: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManagePurchaseContracts)).Succeeded,
        CanApprovePurchaseOrders: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApprovePurchaseOrders)).Succeeded,
        CanAcceptDeliveries: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanAcceptDeliveries)).Succeeded,
        CanViewPayables: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewPayables)).Succeeded,
        CanViewReceipts: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewReceipts)).Succeeded ||
                         (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewReceivables)).Succeeded,
        CanManageReceipts: (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageReceipts)).Succeeded);
}
