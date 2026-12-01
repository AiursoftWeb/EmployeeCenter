using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class ReimbursementHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "reimbursement";
    protected override string Description => "Submit, update, revoke, acknowledge, reimburse, or reject expense reimbursements.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new MineHandler(env),
        new ManageHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env),
        new RevokeHandler(env),
        new AcknowledgeHandler(env),
        new ReimburseActionHandler(env),
        new RejectHandler(env)
    ];

    private sealed class MineHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "mine";
        protected override string Description => "List your own reimbursement claims.";

        private readonly Option<string?> _status = new("--status")
        {
            Description = "Optional status filter: Draft, Applying, Acknowledged, Reimbursed, Rejected, Revoked."
        };

        protected override IEnumerable<Option> CommandOptions() => [_status];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListMyReimbursementsAsync(context.GetValue(_status));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListReimbursementsResponse)result;
            if (response.Reimbursements.Count == 0)
            {
                output.WriteLine("No reimbursements found.");
                return;
            }

            foreach (var r in response.Reimbursements)
            {
                WriteReimbursementLine(output, r);
            }
        }
    }

    private sealed class ManageHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "manage";
        protected override string Description => "List pending, acknowledged, and historical reimbursements for approval (requires CanApproveReimbursement).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ManageReimbursementsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ManageReimbursementsResponse)result;
            WriteSection(output, "Pending", response.Pending);
            WriteSection(output, "Acknowledged", response.Acknowledged);
            WriteSection(output, "History", response.History);
        }

        private static void WriteSection(TextWriter output, string title, List<ReimbursementDto> items)
        {
            output.WriteLine($"== {title} ({CliParsingHelper.FmtInt(items.Count)}) ==");
            foreach (var item in items)
            {
                WriteReimbursementLine(output, item);
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of a reimbursement claim.";

        private readonly Option<int> _id = new("--id") { Description = "Reimbursement ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetReimbursementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteReimbursementDetail(output, ((ReimbursementResponse)result).Reimbursement);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a reimbursement claim (submitted or saved as draft).";

        private readonly Option<string> _expenseTime = new("--expense-time") { Description = "Expense date/time (ISO 8601 UTC, must not be in the future).", Required = true };
        private readonly Option<string> _purpose = new("--purpose") { Description = "Expense purpose/description.", Required = true };
        private readonly Option<decimal> _amount = new("--amount") { Description = "Reimbursement amount (> 0).", Required = true };
        private readonly Option<string> _category = new("--category") { Description = "Expense category (e.g. Travel, Software, Meals).", Required = true };
        private readonly Option<string?> _currency = new("--currency") { Description = "Currency (defaults to server setting)." };
        private readonly Option<string?> _supportingEmail = new("--supporting-email") { Description = "Optional supporting email / reference." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Existing remote invoice vault path (under reimbursement/)." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice/receipt file to upload." };
        private readonly Option<string?> _invoiceSourceUrl = new("--invoice-source-url") { Description = "Optional invoice source URL." };
        private readonly Option<bool> _draft = new("--draft") { Description = "Save as Draft instead of submitting immediately." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _expenseTime, _purpose, _amount, _category, _currency,
            _supportingEmail, _invoicePath, _invoiceFile, _invoiceSourceUrl, _draft
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var invoicePath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "reimbursement", context.GetValue(_invoiceFile), context.GetValue(_invoicePath));

            var request = new SaveReimbursementRequest
            {
                ExpenseTime = CliParsingHelper.ParseUtcDateTime(context.GetValue(_expenseTime)!, "--expense-time"),
                Purpose = context.GetValue(_purpose)!,
                Amount = context.GetValue(_amount),
                Category = context.GetValue(_category)!,
                Currency = context.GetValue(_currency),
                SupportingEmail = context.GetValue(_supportingEmail),
                InvoicePath = invoicePath,
                InvoiceSourceUrl = context.GetValue(_invoiceSourceUrl),
                SaveAsDraft = context.GetValue(_draft)
            };

            return await client.CreateReimbursementAsync(request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = ((ReimbursementResponse)result).Reimbursement;
            output.WriteLine($"Reimbursement #{CliParsingHelper.FmtInt(r.Id)} saved ({r.Status}).");
            WriteReimbursementDetail(output, r);
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a Draft reimbursement (and optionally submit it with --draft false).";

        private readonly Option<int> _id = new("--id") { Description = "Reimbursement ID.", Required = true };
        private readonly Option<string?> _expenseTime = new("--expense-time") { Description = "Expense date/time (ISO 8601 UTC)." };
        private readonly Option<string?> _purpose = new("--purpose") { Description = "Expense purpose/description." };
        private readonly Option<decimal?> _amount = new("--amount") { Description = "Reimbursement amount (> 0)." };
        private readonly Option<string?> _category = new("--category") { Description = "Expense category." };
        private readonly Option<string?> _currency = new("--currency") { Description = "Currency." };
        private readonly Option<string?> _supportingEmail = new("--supporting-email") { Description = "Supporting email / reference." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Existing remote invoice vault path." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice/receipt file to upload." };
        private readonly Option<bool> _clearInvoice = new("--clear-invoice") { Description = "Remove the invoice attachment." };
        private readonly Option<string?> _invoiceSourceUrl = new("--invoice-source-url") { Description = "Invoice source URL." };
        private readonly Option<bool?> _draft = new("--draft") { Description = "Keep as Draft (true) or submit now (false). Defaults to true." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _expenseTime, _purpose, _amount, _category, _currency,
            _supportingEmail, _invoicePath, _invoiceFile, _clearInvoice, _invoiceSourceUrl, _draft
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetReimbursementAsync(id)).Reimbursement;

            var invoicePath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "reimbursement", context.GetValue(_invoiceFile), context.GetValue(_invoicePath),
                existing.InvoicePath, context.GetValue(_clearInvoice));

            var request = new SaveReimbursementRequest
            {
                ExpenseTime = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_expenseTime), "--expense-time") ?? existing.ExpenseTime,
                Purpose = context.GetValue(_purpose) ?? existing.Purpose,
                Amount = context.GetValue(_amount) ?? existing.Amount,
                Category = context.GetValue(_category) ?? existing.Category,
                Currency = context.GetValue(_currency) ?? existing.Currency,
                SupportingEmail = context.GetValue(_supportingEmail) ?? existing.SupportingEmail,
                InvoicePath = invoicePath,
                InvoiceSourceUrl = context.GetValue(_invoiceSourceUrl) ?? existing.InvoiceSourceUrl,
                SaveAsDraft = context.GetValue(_draft) ?? true
            };

            return await client.UpdateReimbursementAsync(id, request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = ((ReimbursementResponse)result).Reimbursement;
            output.WriteLine($"Reimbursement #{CliParsingHelper.FmtInt(r.Id)} updated ({r.Status}).");
            WriteReimbursementDetail(output, r);
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete one of your own Draft reimbursements.";

        private readonly Option<int> _id = new("--id") { Description = "Reimbursement ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteReimbursementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (AiurResponse)result;
            output.WriteLine(response.Message ?? "Draft reimbursement deleted.");
        }
    }

    private sealed class RevokeHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "revoke";
        protected override string Description => "Revoke one of your own Applying reimbursements.";

        private readonly Option<int> _id = new("--id") { Description = "Reimbursement ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RevokeReimbursementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = ((ReimbursementResponse)result).Reimbursement;
            output.WriteLine($"Reimbursement #{CliParsingHelper.FmtInt(r.Id)} is now {r.Status}.");
        }
    }

    private sealed class AcknowledgeHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "acknowledge";
        protected override string Description => "Acknowledge an Applying reimbursement for payout processing (requires CanApproveReimbursement).";

        private readonly Option<int> _id = new("--id") { Description = "Reimbursement ID.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.AcknowledgeReimbursementAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = ((ReimbursementResponse)result).Reimbursement;
            output.WriteLine($"Reimbursement #{CliParsingHelper.FmtInt(r.Id)} acknowledged ({r.Status}).");
        }
    }

    private sealed class ReimburseActionHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "reimburse";
        protected override string Description => "Mark an Applying or Acknowledged reimbursement as Reimbursed (requires CanApproveReimbursement).";

        private readonly Option<int> _id = new("--id") { Description = "Reimbursement ID.", Required = true };
        private readonly Option<string> _comment = new("--comment") { Description = "Approval / payout comment.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id, _comment];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ReimburseAsync(context.GetValue(_id), context.GetValue(_comment)!);

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = ((ReimbursementResponse)result).Reimbursement;
            output.WriteLine($"Reimbursement #{CliParsingHelper.FmtInt(r.Id)} marked as {r.Status}.");
        }
    }

    private sealed class RejectHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "reject";
        protected override string Description => "Reject an Applying or Acknowledged reimbursement (requires CanApproveReimbursement).";

        private readonly Option<int> _id = new("--id") { Description = "Reimbursement ID.", Required = true };
        private readonly Option<string> _comment = new("--comment") { Description = "Rejection reason.", Required = true };

        protected override IEnumerable<Option> CommandOptions() => [_id, _comment];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RejectReimbursementAsync(context.GetValue(_id), context.GetValue(_comment)!);

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = ((ReimbursementResponse)result).Reimbursement;
            output.WriteLine($"Reimbursement #{CliParsingHelper.FmtInt(r.Id)} marked as {r.Status}.");
        }
    }

    private static void WriteReimbursementLine(TextWriter output, ReimbursementDto r)
    {
        var submitter = r.SubmitterDisplayName ?? r.SubmitterUserName ?? r.SubmitterId;
        output.WriteLine(
            $"#{CliParsingHelper.FmtInt(r.Id)} [{r.Status}] {CliParsingHelper.FmtDate(r.ExpenseTime)} | {submitter} | {CliParsingHelper.FmtDecimal(r.Amount)} {r.Currency} | {r.Category} | {r.Purpose}");
    }

    private static void WriteReimbursementDetail(TextWriter output, ReimbursementDto r)
    {
        output.WriteLine($"ID:          #{CliParsingHelper.FmtInt(r.Id)}");
        output.WriteLine($"Status:      {r.Status}");
        output.WriteLine($"Submitter:   {r.SubmitterDisplayName ?? "-"} ({r.SubmitterUserName ?? r.SubmitterId})");
        output.WriteLine($"Expense:     {CliParsingHelper.FmtDate(r.ExpenseTime)}");
        output.WriteLine($"Amount:      {CliParsingHelper.FmtDecimal(r.Amount)} {r.Currency}");
        output.WriteLine($"Category:    {r.Category}");
        output.WriteLine($"Purpose:     {r.Purpose}");
        if (!string.IsNullOrWhiteSpace(r.SupportingEmail))
        {
            output.WriteLine($"Email Ref:   {r.SupportingEmail}");
        }

        if (!string.IsNullOrWhiteSpace(r.InvoicePath))
        {
            output.WriteLine($"Invoice:     {r.InvoicePath} ({r.InvoiceUrl ?? "-"})");
        }

        if (!string.IsNullOrWhiteSpace(r.InvoiceSourceUrl))
        {
            output.WriteLine($"Source URL:  {r.InvoiceSourceUrl}");
        }

        if (!string.IsNullOrWhiteSpace(r.ReviewedById))
        {
            output.WriteLine($"Reviewed By: {r.ReviewedByDisplayName ?? r.ReviewedByUserName ?? r.ReviewedById}");
        }

        if (!string.IsNullOrWhiteSpace(r.Comment))
        {
            output.WriteLine($"Comment:     {r.Comment}");
        }
    }
}
