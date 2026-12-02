using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class CollectionHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "collection";
    protected override string Description => "Manage collection channels and payment records.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new TerminateHandler(env),
        new RecordCreateHandler(env),
        new RecordUpdateHandler(env),
        new RecordDeleteHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List collection channels.";

        private readonly Option<string?> _status = new("--status") { Description = "Filter by status (Active, Terminated)." };
        private readonly Option<int?> _payerId = new("--payer-id") { Description = "Filter by payer company entity ID." };
        private readonly Option<int?> _payeeId = new("--payee-id") { Description = "Filter by payee company entity ID." };
        private readonly Option<int?> _contractId = new("--contract-id") { Description = "Filter by contract ID." };
        protected override IEnumerable<Option> CommandOptions() => [_status, _payerId, _payeeId, _contractId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListCollectionChannelsAsync(
                context.GetValue(_status),
                context.GetValue(_payerId),
                context.GetValue(_payeeId),
                context.GetValue(_contractId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (CollectionChannelListResponse)result;
            output.WriteLine($"Collection Channels ({CliParsingHelper.FmtInt(r.Channels.Count)}):");
            if (r.Channels.Count == 0)
            {
                output.WriteLine("  (none)");
                return;
            }

            foreach (var c in r.Channels)
            {
                output.WriteLine(
                    $"  #{CliParsingHelper.FmtInt(c.Id)} [{c.Status}] {c.PayerName ?? "#" + CliParsingHelper.FmtInt(c.PayerId)} -> {c.PayeeName ?? "#" + CliParsingHelper.FmtInt(c.PayeeId)} | {CliParsingHelper.FmtDecimal(c.ReferenceAmount)} {c.Currency} | {(c.IsRecurring ? c.RecurringPeriod : "One-off")} | Records: {CliParsingHelper.FmtInt(c.RecordCount)}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get collection channel details and records.";

        private readonly Option<int> _id = new("--id") { Description = "Collection channel ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetCollectionChannelAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteChannelDetail(output, (CollectionChannelDetailResponse)result);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a collection channel (requires CanManageCollectionChannels).";

        private readonly Option<int> _payerId = new("--payer-id") { Description = "Payer company entity ID.", Required = true };
        private readonly Option<int> _payeeId = new("--payee-id") { Description = "Payee company entity ID.", Required = true };
        private readonly Option<int?> _contractId = new("--contract-id") { Description = "Optional contract ID." };
        private readonly Option<decimal> _amount = new("--amount") { Description = "Reference amount.", Required = true };
        private readonly Option<string> _currency = new("--currency") { Description = "Currency code (default: CNY).", DefaultValueFactory = _ => "CNY" };
        private readonly Option<string> _method = new("--payment-method") { Description = "Payment method.", Required = true };
        private readonly Option<string> _startBilling = new("--start-billing-date") { Description = "Start billing date (ISO 8601).", Required = true };
        private readonly Option<string> _firstPayment = new("--first-payment-date") { Description = "First payment date (ISO 8601).", Required = true };
        private readonly Option<bool> _recurring = new("--recurring") { Description = "Whether this channel is recurring." };
        private readonly Option<string> _period = new("--period") { Description = "Recurring period (Month, Quarter, Year, etc.).", DefaultValueFactory = _ => "Month" };

        protected override IEnumerable<Option> CommandOptions() =>
            [_payerId, _payeeId, _contractId, _amount, _currency, _method, _startBilling, _firstPayment, _recurring, _period];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateCollectionChannelAsync(new CreateCollectionChannelRequest
            {
                PayerId = context.GetValue(_payerId),
                PayeeId = context.GetValue(_payeeId),
                ContractId = context.GetValue(_contractId),
                ReferenceAmount = context.GetValue(_amount),
                Currency = context.GetValue(_currency) ?? "CNY",
                PaymentMethod = context.GetValue(_method)!,
                StartBillingDate = CliParsingHelper.ParseUtcDateTime(context.GetValue(_startBilling)!, "--start-billing-date"),
                FirstPaymentDate = CliParsingHelper.ParseUtcDateTime(context.GetValue(_firstPayment)!, "--first-payment-date"),
                IsRecurring = context.GetValue(_recurring),
                RecurringPeriod = context.GetValue(_period) ?? "Month"
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteChannelDetail(output, (CollectionChannelDetailResponse)result);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a collection channel.";

        private readonly Option<int> _id = new("--id") { Description = "Collection channel ID.", Required = true };
        private readonly Option<int?> _payerId = new("--payer-id") { Description = "Payer company entity ID." };
        private readonly Option<int?> _payeeId = new("--payee-id") { Description = "Payee company entity ID." };
        private readonly Option<int?> _contractId = new("--contract-id") { Description = "Contract ID." };
        private readonly Option<bool> _clearContract = new("--clear-contract") { Description = "Unlink contract." };
        private readonly Option<decimal?> _amount = new("--amount") { Description = "Reference amount." };
        private readonly Option<string?> _currency = new("--currency") { Description = "Currency code." };
        private readonly Option<string?> _method = new("--payment-method") { Description = "Payment method." };
        private readonly Option<string?> _startBilling = new("--start-billing-date") { Description = "Start billing date." };
        private readonly Option<string?> _firstPayment = new("--first-payment-date") { Description = "First payment date." };
        private readonly Option<bool?> _recurring = new("--recurring") { Description = "Whether recurring (true/false)." };
        private readonly Option<string?> _period = new("--period") { Description = "Recurring period." };
        private readonly Option<string?> _status = new("--status") { Description = "Status (Active, Terminated)." };

        protected override IEnumerable<Option> CommandOptions() =>
            [_id, _payerId, _payeeId, _contractId, _clearContract, _amount, _currency, _method, _startBilling, _firstPayment, _recurring, _period, _status];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.UpdateCollectionChannelAsync(context.GetValue(_id), new UpdateCollectionChannelRequest
            {
                PayerId = context.GetValue(_payerId),
                PayeeId = context.GetValue(_payeeId),
                ContractId = context.GetValue(_contractId),
                ClearContract = context.GetValue(_clearContract),
                ReferenceAmount = context.GetValue(_amount),
                Currency = context.GetValue(_currency),
                PaymentMethod = context.GetValue(_method),
                StartBillingDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_startBilling), "--start-billing-date"),
                FirstPaymentDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_firstPayment), "--first-payment-date"),
                IsRecurring = context.GetValue(_recurring),
                RecurringPeriod = context.GetValue(_period),
                Status = context.GetValue(_status)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteChannelDetail(output, (CollectionChannelDetailResponse)result);
    }

    private sealed class TerminateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "terminate";
        protected override string Description => "Terminate an active collection channel.";

        private readonly Option<int> _id = new("--id") { Description = "Collection channel ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.TerminateCollectionChannelAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteChannelDetail(output, (CollectionChannelDetailResponse)result);
    }

    private sealed class RecordCreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "record-create";
        protected override string Description => "Add a payment record to a collection channel.";

        private readonly Option<int> _channelId = new("--channel-id") { Description = "Collection channel ID.", Required = true };
        private readonly Option<decimal> _expected = new("--expected") { Description = "Expected amount.", Required = true };
        private readonly Option<decimal> _actual = new("--actual") { Description = "Actual amount.", DefaultValueFactory = _ => 0m };
        private readonly Option<string> _dueDate = new("--due-date") { Description = "Due date (ISO 8601).", Required = true };
        private readonly Option<string?> _paidDate = new("--paid-date") { Description = "Paid date (ISO 8601)." };
        private readonly Option<string> _status = new("--status") { Description = "Status (Pending, Settled, Overdue, Cancelled).", DefaultValueFactory = _ => "Pending" };
        private readonly Option<string?> _txId = new("--transaction-id") { Description = "Bank transaction ID." };
        private readonly Option<string?> _remark = new("--remark") { Description = "Optional remark." };
        private readonly Option<string?> _receiptFile = new("--receipt-file") { Description = "Local receipt file to upload." };
        private readonly Option<string?> _receiptPath = new("--receipt-path") { Description = "Already-uploaded vault path (collection-record/...)." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Already-uploaded vault path (collection-record/...)." };
        private readonly Option<string?> _swiftFile = new("--swift-file") { Description = "Local SWIFT receipt file to upload." };
        private readonly Option<string?> _swiftPath = new("--swift-path") { Description = "Already-uploaded vault path (collection-record/...)." };

        protected override IEnumerable<Option> CommandOptions() =>
            [_channelId, _expected, _actual, _dueDate, _paidDate, _status, _txId, _remark, _receiptFile, _receiptPath, _invoiceFile, _invoicePath, _swiftFile, _swiftPath];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var receipt = await CliParsingHelper.ResolveUploadedPathAsync(client, "collection", context.GetValue(_receiptFile), context.GetValue(_receiptPath));
            var invoice = await CliParsingHelper.ResolveUploadedPathAsync(client, "collection", context.GetValue(_invoiceFile), context.GetValue(_invoicePath));
            var swift = await CliParsingHelper.ResolveUploadedPathAsync(client, "collection", context.GetValue(_swiftFile), context.GetValue(_swiftPath));

            return await client.CreateCollectionRecordAsync(context.GetValue(_channelId), new CreateCollectionRecordRequest
            {
                ExpectedAmount = context.GetValue(_expected),
                ActualAmount = context.GetValue(_actual),
                DueDate = CliParsingHelper.ParseUtcDateTime(context.GetValue(_dueDate)!, "--due-date"),
                PaidDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_paidDate), "--paid-date"),
                Status = context.GetValue(_status) ?? "Pending",
                TransactionId = context.GetValue(_txId),
                Remark = context.GetValue(_remark),
                ReceiptPath = receipt,
                InvoicePath = invoice,
                SwiftReceiptPath = swift
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteRecord(output, ((CollectionRecordDetailResponse)result).Record);
    }

    private sealed class RecordUpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "record-update";
        protected override string Description => "Update a collection payment record.";

        private readonly Option<int> _id = new("--id") { Description = "Collection record ID.", Required = true };
        private readonly Option<decimal?> _expected = new("--expected") { Description = "Expected amount." };
        private readonly Option<decimal?> _actual = new("--actual") { Description = "Actual amount." };
        private readonly Option<string?> _dueDate = new("--due-date") { Description = "Due date." };
        private readonly Option<string?> _paidDate = new("--paid-date") { Description = "Paid date." };
        private readonly Option<bool> _clearPaidDate = new("--clear-paid-date") { Description = "Clear paid date." };
        private readonly Option<string?> _status = new("--status") { Description = "Status." };
        private readonly Option<string?> _txId = new("--transaction-id") { Description = "Bank transaction ID." };
        private readonly Option<string?> _remark = new("--remark") { Description = "Remark." };
        private readonly Option<string?> _receiptFile = new("--receipt-file") { Description = "Local receipt file to upload." };
        private readonly Option<string?> _receiptPath = new("--receipt-path") { Description = "Remote receipt path." };
        private readonly Option<bool> _clearReceipt = new("--clear-receipt") { Description = "Clear receipt path." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Remote invoice path." };
        private readonly Option<bool> _clearInvoice = new("--clear-invoice") { Description = "Clear invoice path." };
        private readonly Option<string?> _swiftFile = new("--swift-file") { Description = "Local SWIFT receipt file to upload." };
        private readonly Option<string?> _swiftPath = new("--swift-path") { Description = "Remote SWIFT receipt path." };
        private readonly Option<bool> _clearSwift = new("--clear-swift") { Description = "Clear SWIFT receipt path." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _expected, _actual, _dueDate, _paidDate, _clearPaidDate, _status, _txId, _remark,
            _receiptFile, _receiptPath, _clearReceipt, _invoiceFile, _invoicePath, _clearInvoice,
            _swiftFile, _swiftPath, _clearSwift
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var clearReceipt = context.GetValue(_clearReceipt);
            var clearInvoice = context.GetValue(_clearInvoice);
            var clearSwift = context.GetValue(_clearSwift);
            var receipt = await CliParsingHelper.ResolveUploadedPathAsync(client, "collection", context.GetValue(_receiptFile), context.GetValue(_receiptPath), clear: clearReceipt);
            var invoice = await CliParsingHelper.ResolveUploadedPathAsync(client, "collection", context.GetValue(_invoiceFile), context.GetValue(_invoicePath), clear: clearInvoice);
            var swift = await CliParsingHelper.ResolveUploadedPathAsync(client, "collection", context.GetValue(_swiftFile), context.GetValue(_swiftPath), clear: clearSwift);

            return await client.UpdateCollectionRecordAsync(context.GetValue(_id), new UpdateCollectionRecordRequest
            {
                ExpectedAmount = context.GetValue(_expected),
                ActualAmount = context.GetValue(_actual),
                DueDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_dueDate), "--due-date"),
                PaidDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_paidDate), "--paid-date"),
                ClearPaidDate = context.GetValue(_clearPaidDate),
                Status = context.GetValue(_status),
                TransactionId = context.GetValue(_txId),
                Remark = context.GetValue(_remark),
                ReceiptPath = receipt,
                ClearReceipt = clearReceipt,
                InvoicePath = invoice,
                ClearInvoice = clearInvoice,
                SwiftReceiptPath = swift,
                ClearSwiftReceipt = clearSwift
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteRecord(output, ((CollectionRecordDetailResponse)result).Record);
    }

    private sealed class RecordDeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "record-delete";
        protected override string Description => "Delete a collection payment record.";

        private readonly Option<int> _id = new("--id") { Description = "Collection record ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteCollectionRecordAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Collection record deleted.");
    }

    private static void WriteChannelDetail(TextWriter output, CollectionChannelDetailResponse resp)
    {
        var c = resp.Channel;
        output.WriteLine($"Collection Channel #{CliParsingHelper.FmtInt(c.Id)} [{c.Status}]");
        output.WriteLine($"  Payer: {c.PayerName ?? "-"} (#{CliParsingHelper.FmtInt(c.PayerId)}) -> Payee: {c.PayeeName ?? "-"} (#{CliParsingHelper.FmtInt(c.PayeeId)})");
        output.WriteLine($"  Reference Amount: {CliParsingHelper.FmtDecimal(c.ReferenceAmount)} {c.Currency} | Method: {c.PaymentMethod}");
        output.WriteLine($"  Recurring: {(c.IsRecurring ? c.RecurringPeriod : "No")} | Start: {CliParsingHelper.FmtDate(c.StartBillingDate)} | First Payment: {CliParsingHelper.FmtDate(c.FirstPaymentDate)}");
        if (c.ContractId.HasValue)
        {
            output.WriteLine($"  Contract: #{CliParsingHelper.FmtInt(c.ContractId.Value)} {c.ContractName}");
        }
        output.WriteLine($"  Records ({CliParsingHelper.FmtInt(resp.Records.Count)}):");
        foreach (var r in resp.Records)
        {
            output.WriteLine($"    - #{CliParsingHelper.FmtInt(r.Id)} [{r.Status}] Due {CliParsingHelper.FmtDate(r.DueDate)} | Expected {CliParsingHelper.FmtDecimal(r.ExpectedAmount)} | Actual {CliParsingHelper.FmtDecimal(r.ActualAmount)}");
        }
    }

    private static void WriteRecord(TextWriter output, CollectionRecordDto r)
    {
        output.WriteLine($"Collection Record #{CliParsingHelper.FmtInt(r.Id)} (Channel #{CliParsingHelper.FmtInt(r.ChannelId)}) [{r.Status}]");
        output.WriteLine($"  Expected: {CliParsingHelper.FmtDecimal(r.ExpectedAmount)} | Actual: {CliParsingHelper.FmtDecimal(r.ActualAmount)} | Due: {CliParsingHelper.FmtDate(r.DueDate)}");
        if (r.PaidDate.HasValue) output.WriteLine($"  Paid: {CliParsingHelper.FmtDate(r.PaidDate.Value)}");
        if (!string.IsNullOrWhiteSpace(r.TransactionId)) output.WriteLine($"  Transaction ID: {r.TransactionId}");
        if (!string.IsNullOrWhiteSpace(r.Remark)) output.WriteLine($"  Remark: {r.Remark}");
    }
}
