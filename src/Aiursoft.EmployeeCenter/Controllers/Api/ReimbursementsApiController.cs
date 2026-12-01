using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/reimbursements")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ReimbursementsApiController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    StorageService storageService,
    IAuthorizationService authorizationService,
    GlobalSettingsService globalSettingsService) : ControllerBase
{
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] string? status)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var query = dbContext.Reimbursements
            .AsNoTracking()
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .Where(r => r.SubmitterId == user.Id);

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ReimbursementStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
            {
                var valid = string.Join(", ", Enum.GetNames<ReimbursementStatus>());
                return this.InvalidInput($"Invalid status '{status}'. Valid values: {valid}.");
            }

            query = query.Where(r => r.Status == parsedStatus);
        }

        var list = await query
            .OrderByDescending(r => r.SubmittedAt)
            .ToListAsync();

        return this.Protocol(new ListReimbursementsResponse
        {
            Code = Code.ResultShown,
            Message = "Your reimbursement applications retrieved.",
            Reimbursements = list.Select(r => ToDto(r, canApprove: false)).ToList()
        });
    }

    [HttpGet("manage")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanApproveReimbursement)]
    public async Task<IActionResult> Manage()
    {
        var user = await userManager.GetUserAsync(User);
        var currentUserId = user?.Id;

        var pending = await dbContext.Reimbursements
            .AsNoTracking()
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .Where(r => r.Status == ReimbursementStatus.Applying)
            .OrderBy(r => r.SubmittedAt)
            .ToListAsync();

        var acknowledged = await dbContext.Reimbursements
            .AsNoTracking()
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .Where(r => r.Status == ReimbursementStatus.Acknowledged)
            .OrderBy(r => r.SubmittedAt)
            .ToListAsync();

        var history = await dbContext.Reimbursements
            .AsNoTracking()
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .Where(r => r.Status == ReimbursementStatus.Reimbursed ||
                        r.Status == ReimbursementStatus.Rejected ||
                        r.Status == ReimbursementStatus.Revoked)
            .OrderByDescending(r => r.ReviewedAt ?? r.SubmittedAt)
            .Take(100)
            .ToListAsync();

        return this.Protocol(new ManageReimbursementsResponse
        {
            Code = Code.ResultShown,
            Message = "Reimbursement approval queues retrieved.",
            Pending = pending.Select(r => ToDto(r, canApprove: r.SubmitterId != currentUserId)).ToList(),
            Acknowledged = acknowledged.Select(r => ToDto(r, canApprove: r.SubmitterId != currentUserId)).ToList(),
            History = history.Select(r => ToDto(r, canApprove: false)).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var reimbursement = await dbContext.Reimbursements
            .AsNoTracking()
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (reimbursement == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Reimbursement #{id} was not found."
            });
        }

        var canApprovePolicy = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApproveReimbursement)).Succeeded;
        if (reimbursement.SubmitterId != user.Id && !canApprovePolicy)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.Unauthorized,
                Message = "You do not have permission to view this reimbursement."
            });
        }

        return this.Protocol(new ReimbursementResponse
        {
            Code = Code.ResultShown,
            Message = "Reimbursement retrieved.",
            Reimbursement = ToDto(reimbursement, canApprove: canApprovePolicy && reimbursement.SubmitterId != user.Id)
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Create([FromBody] SaveReimbursementRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var validationError = ValidateReimbursementInput(request);
        if (validationError != null)
        {
            return this.InvalidInput(validationError);
        }

        var currency = string.IsNullOrWhiteSpace(request.Currency)
            ? await globalSettingsService.GetSettingValueAsync(SettingsMap.DefaultPayrollCurrency)
            : request.Currency.Trim();

        var reimbursement = new Reimbursement
        {
            SubmitterId = user.Id,
            Submitter = user,
            ExpenseTime = request.ExpenseTime,
            Purpose = request.Purpose.Trim(),
            SupportingEmail = TrimOrNull(request.SupportingEmail),
            InvoicePath = TrimOrNull(request.InvoicePath),
            Amount = request.Amount,
            Currency = currency,
            Category = request.Category.Trim(),
            InvoiceSourceUrl = TrimOrNull(request.InvoiceSourceUrl),
            Status = request.SaveAsDraft ? ReimbursementStatus.Draft : ReimbursementStatus.Applying
        };

        dbContext.Reimbursements.Add(reimbursement);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new ReimbursementResponse
        {
            Code = Code.JobDone,
            Message = $"Reimbursement #{reimbursement.Id} created ({reimbursement.Status}).",
            Reimbursement = ToDto(reimbursement, canApprove: false)
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Update(int id, [FromBody] SaveReimbursementRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var reimbursement = await dbContext.Reimbursements
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .FirstOrDefaultAsync(r => r.Id == id && r.SubmitterId == user.Id);

        if (reimbursement == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Reimbursement #{id} was not found."
            });
        }

        if (reimbursement.Status != ReimbursementStatus.Draft)
        {
            return this.InvalidInput("Only draft reimbursements can be edited.");
        }

        var validationError = ValidateReimbursementInput(request);
        if (validationError != null)
        {
            return this.InvalidInput(validationError);
        }

        var newInvoicePath = TrimOrNull(request.InvoicePath);
        if (newInvoicePath != null)
        {
            reimbursement.InvoicePath = newInvoicePath;
        }

        reimbursement.ExpenseTime = request.ExpenseTime;
        reimbursement.Purpose = request.Purpose.Trim();
        reimbursement.SupportingEmail = TrimOrNull(request.SupportingEmail);
        reimbursement.Amount = request.Amount;
        if (!string.IsNullOrWhiteSpace(request.Currency))
        {
            reimbursement.Currency = request.Currency.Trim();
        }

        reimbursement.Category = request.Category.Trim();
        reimbursement.InvoiceSourceUrl = TrimOrNull(request.InvoiceSourceUrl);
        reimbursement.Status = request.SaveAsDraft ? ReimbursementStatus.Draft : ReimbursementStatus.Applying;

        await dbContext.SaveChangesAsync();

        return this.Protocol(new ReimbursementResponse
        {
            Code = Code.JobDone,
            Message = $"Reimbursement #{reimbursement.Id} updated ({reimbursement.Status}).",
            Reimbursement = ToDto(reimbursement, canApprove: false)
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Delete(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var reimbursement = await dbContext.Reimbursements
            .FirstOrDefaultAsync(r => r.Id == id && r.SubmitterId == user.Id);

        if (reimbursement == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Reimbursement #{id} was not found."
            });
        }

        if (reimbursement.Status != ReimbursementStatus.Draft)
        {
            return this.InvalidInput("Only draft reimbursements can be deleted.");
        }

        dbContext.Reimbursements.Remove(reimbursement);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Reimbursement #{id} deleted."
        });
    }

    [HttpPost("{id:int}/revoke")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanSubmitReimbursement)]
    public async Task<IActionResult> Revoke(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var reimbursement = await dbContext.Reimbursements
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .FirstOrDefaultAsync(r => r.Id == id && r.SubmitterId == user.Id);

        if (reimbursement == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Reimbursement #{id} was not found."
            });
        }

        if (reimbursement.Status != ReimbursementStatus.Applying)
        {
            return this.InvalidInput("Only reimbursements with status 'Applying' can be revoked.");
        }

        reimbursement.Status = ReimbursementStatus.Revoked;
        await dbContext.SaveChangesAsync();

        return this.Protocol(new ReimbursementResponse
        {
            Code = Code.JobDone,
            Message = $"Reimbursement #{reimbursement.Id} revoked.",
            Reimbursement = ToDto(reimbursement, canApprove: false)
        });
    }

    [HttpPost("{id:int}/acknowledge")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanApproveReimbursement)]
    public async Task<IActionResult> Acknowledge(int id)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var reimbursement = await dbContext.Reimbursements
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (reimbursement == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Reimbursement #{id} was not found."
            });
        }

        if (reimbursement.SubmitterId == user.Id)
        {
            return this.InvalidInput("You cannot approve your own reimbursement request.");
        }

        if (reimbursement.Status != ReimbursementStatus.Applying)
        {
            return this.InvalidInput("Only 'Applying' requests can be acknowledged.");
        }

        reimbursement.Status = ReimbursementStatus.Acknowledged;
        reimbursement.ReviewedById = user.Id;
        reimbursement.ReviewedBy = user;
        reimbursement.ReviewedAt = DateTime.UtcNow;
        await dbContext.SaveChangesAsync();

        return this.Protocol(new ReimbursementResponse
        {
            Code = Code.JobDone,
            Message = $"Reimbursement #{reimbursement.Id} acknowledged.",
            Reimbursement = ToDto(reimbursement, canApprove: true)
        });
    }

    [HttpPost("{id:int}/reimburse")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanApproveReimbursement)]
    public async Task<IActionResult> Reimburse(int id, [FromBody] ReviewReimbursementRequest request) =>
        await FinalizeReviewAsync(id, request, ReimbursementStatus.Reimbursed);

    [HttpPost("{id:int}/reject")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanApproveReimbursement)]
    public async Task<IActionResult> Reject(int id, [FromBody] ReviewReimbursementRequest request) =>
        await FinalizeReviewAsync(id, request, ReimbursementStatus.Rejected);

    private async Task<IActionResult> FinalizeReviewAsync(int id, ReviewReimbursementRequest request, ReimbursementStatus targetStatus)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Authenticated user could not be loaded."
            });
        }

        var reimbursement = await dbContext.Reimbursements
            .Include(r => r.Submitter)
            .Include(r => r.ReviewedBy)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (reimbursement == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Reimbursement #{id} was not found."
            });
        }

        if (reimbursement.SubmitterId == user.Id)
        {
            return this.InvalidInput("You cannot approve your own reimbursement request.");
        }

        if (reimbursement.Status != ReimbursementStatus.Applying && reimbursement.Status != ReimbursementStatus.Acknowledged)
        {
            return this.InvalidInput($"Reimbursement #{id} in status '{reimbursement.Status}' cannot be marked as '{targetStatus}'.");
        }

        if (string.IsNullOrWhiteSpace(request.Comment))
        {
            return this.InvalidInput("Comment is required.");
        }

        reimbursement.Status = targetStatus;
        reimbursement.Comment = request.Comment.Trim();
        reimbursement.ReviewedById = user.Id;
        reimbursement.ReviewedBy = user;
        reimbursement.ReviewedAt = DateTime.UtcNow;
        await dbContext.SaveChangesAsync();

        return this.Protocol(new ReimbursementResponse
        {
            Code = Code.JobDone,
            Message = $"Reimbursement #{reimbursement.Id} marked as {targetStatus}.",
            Reimbursement = ToDto(reimbursement, canApprove: false)
        });
    }

    private string? ValidateReimbursementInput(SaveReimbursementRequest request)
    {
        if (request.ExpenseTime > DateTime.UtcNow)
        {
            return "Expense time cannot be in the future.";
        }

        var invoicePath = TrimOrNull(request.InvoicePath);
        if (invoicePath != null)
        {
            if (!invoicePath.StartsWith("reimbursement/", StringComparison.Ordinal))
            {
                return "InvoicePath must start with 'reimbursement/'. Upload first using purpose 'reimbursement'.";
            }

            try
            {
                var physicalPath = storageService.GetFilePhysicalPath(invoicePath, isVault: true);
                if (!System.IO.File.Exists(physicalPath))
                {
                    return "InvoicePath does not exist on the server. Please upload the file first.";
                }
            }
            catch (ArgumentException)
            {
                return "InvoicePath is not a valid storage path.";
            }
        }

        return null;
    }

    private ReimbursementDto ToDto(Reimbursement r, bool canApprove) => new()
    {
        Id = r.Id,
        SubmitterId = r.SubmitterId,
        SubmitterUserName = r.Submitter.UserName,
        SubmitterDisplayName = r.Submitter.DisplayName,
        ExpenseTime = r.ExpenseTime,
        SubmittedAt = r.SubmittedAt,
        Purpose = r.Purpose,
        SupportingEmail = r.SupportingEmail,
        InvoicePath = r.InvoicePath,
        InvoiceUrl = string.IsNullOrWhiteSpace(r.InvoicePath) ? null : storageService.RelativePathToInternetUrl(r.InvoicePath, isVault: true),
        Amount = r.Amount,
        Currency = r.Currency,
        Category = r.Category,
        InvoiceSourceUrl = r.InvoiceSourceUrl,
        Status = r.Status.ToString(),
        Comment = r.Comment,
        ReviewedById = r.ReviewedById,
        ReviewedByUserName = r.ReviewedBy?.UserName,
        ReviewedByDisplayName = r.ReviewedBy?.DisplayName,
        ReviewedAt = r.ReviewedAt,
        CanApprove = canApprove
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
