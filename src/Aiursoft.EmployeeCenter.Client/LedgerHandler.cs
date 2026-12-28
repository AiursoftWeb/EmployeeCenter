using System.CommandLine;
using System.Globalization;
using System.Text;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class LedgerHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "ledger";
    protected override string Description => "Manage double-entry accounting accounts, transactions, OCR results, and financial analytics.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new EntitiesHandler(env),
        new AccountHandler(env),
        new TransactionHandler(env),
        new SummaryHandler(env),
        new TrialBalanceHandler(env),
        new ExportHandler(env),
        new ChartHandler(env),
        new AssetTrendHandler(env),
        new DistributionHandler(env)
    ];

    private sealed class EntitiesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "entities";
        protected override string Description => "List all company entities with ledger enabled.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListLedgerEntitiesAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListLedgerEntitiesResponse)result;
            if (response.Entities.Count == 0)
            {
                output.WriteLine("No ledger-enabled company entities found.");
                return;
            }

            foreach (var entity in response.Entities)
            {
                var lockSuffix = entity.LockedBeforeDate.HasValue
                    ? $" | Locked Before: {CliParsingHelper.FmtDate(entity.LockedBeforeDate.Value)}"
                    : string.Empty;
                output.WriteLine(
                    $"#{CliParsingHelper.FmtInt(entity.Id)}  {entity.CompanyName} ({entity.EntityCode}) | Base Currency: {entity.BaseCurrency}{lockSuffix}");
            }
        }
    }

    private sealed class AccountHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "account";
        protected override string Description => "List, create, or update ledger finance accounts.";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListAccountsHandler(env),
            new CreateAccountHandler(env),
            new UpdateAccountHandler(env)
        ];

        private sealed class ListAccountsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List finance accounts and live balances for a company entity.";

            private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
            private readonly Option<bool> _activeOnly = new("--active-only") { Description = "Exclude archived accounts." };

            protected override IEnumerable<Option> CommandOptions() => [_entity, _activeOnly];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListLedgerAccountsAsync(context.GetValue(_entity), includeArchived: !context.GetValue(_activeOnly));

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (ListLedgerAccountsResponse)result;
                output.WriteLine($"Entity: #{CliParsingHelper.FmtInt(response.EntityId)} {response.EntityName} ({response.BaseCurrency})");
                if (response.Accounts.Count == 0)
                {
                    output.WriteLine("No accounts found.");
                    return;
                }

                foreach (var account in response.Accounts)
                {
                    var flags = new List<string>();
                    if (account.ShowInDashboard) flags.Add("Dashboard");
                    if (account.IsArchived) flags.Add("Archived");
                    var suffix = flags.Count > 0 ? $" [{string.Join(", ", flags)}]" : string.Empty;
                    output.WriteLine(
                        $"#{CliParsingHelper.FmtInt(account.Id)}  [{account.AccountType}] {account.AccountName} | Balance: {CliParsingHelper.FmtDecimal(account.Balance)} {account.Currency}{suffix}");
                }
            }
        }

        private sealed class CreateAccountHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create a new finance account under a ledger-enabled company entity.";

            private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
            private readonly Option<string> _name = new("--name") { Description = "Account name.", Required = true };
            private readonly Option<string> _type = new("--type") { Description = "Account type: Asset, Liability, Equity, Income, Expense.", Required = true };
            private readonly Option<string> _currency = new("--currency") { Description = "Account currency (default: CNY).", DefaultValueFactory = _ => "CNY" };
            private readonly Option<bool> _showInDashboard = new("--show-in-dashboard") { Description = "Pin account on ledger dashboard." };

            protected override IEnumerable<Option> CommandOptions() => [_entity, _name, _type, _currency, _showInDashboard];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateLedgerAccountAsync(context.GetValue(_entity), new SaveLedgerAccountRequest
                {
                    AccountName = context.GetValue(_name)!,
                    AccountType = context.GetValue(_type)!,
                    Currency = context.GetValue(_currency) ?? "CNY",
                    ShowInDashboard = context.GetValue(_showInDashboard),
                    IsArchived = false
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var account = ((LedgerAccountResponse)result).Account;
                output.WriteLine(
                    $"Created account #{CliParsingHelper.FmtInt(account.Id)}: [{account.AccountType}] {account.AccountName} ({account.Currency})");
            }
        }

        private sealed class UpdateAccountHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "update";
            protected override string Description => "Update a finance account (name, type, currency, dashboard visibility, or archive state).";

            private readonly Option<int> _id = new("--id") { Description = "Account ID.", Required = true };
            private readonly Option<string> _name = new("--name") { Description = "Account name.", Required = true };
            private readonly Option<string> _type = new("--type") { Description = "Account type: Asset, Liability, Equity, Income, Expense.", Required = true };
            private readonly Option<string> _currency = new("--currency") { Description = "Account currency.", Required = true };
            private readonly Option<bool> _showInDashboard = new("--show-in-dashboard") { Description = "Pin account on ledger dashboard." };
            private readonly Option<bool> _archived = new("--archived") { Description = "Mark account as archived." };

            protected override IEnumerable<Option> CommandOptions() => [_id, _name, _type, _currency, _showInDashboard, _archived];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.UpdateLedgerAccountAsync(context.GetValue(_id), new SaveLedgerAccountRequest
                {
                    AccountName = context.GetValue(_name)!,
                    AccountType = context.GetValue(_type)!,
                    Currency = context.GetValue(_currency)!,
                    ShowInDashboard = context.GetValue(_showInDashboard),
                    IsArchived = context.GetValue(_archived)
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var account = ((LedgerAccountResponse)result).Account;
                output.WriteLine(
                    $"Updated account #{CliParsingHelper.FmtInt(account.Id)}: [{account.AccountType}] {account.AccountName} ({account.Currency}) | Archived: {account.IsArchived}");
            }
        }
    }

    private sealed class TransactionHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "tx";
        protected override string Description => "List, inspect, create, update, delete, or check OCR for ledger transactions.";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListTxHandler(env),
            new GetTxHandler(env),
            new CreateTxHandler(env),
            new UpdateTxHandler(env),
            new DeleteTxHandler(env),
            new OcrTxHandler(env)
        ];

        private sealed class ListTxHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List ledger transactions for a company entity.";

            private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
            private readonly Option<int?> _account = new("--account") { Description = "Filter by source or destination account ID." };
            private readonly Option<int?> _year = new("--year") { Description = "Filter by year (e.g. 2026)." };
            private readonly Option<int?> _month = new("--month") { Description = "Filter by month (1-12; requires --year)." };
            private readonly Option<string?> _fromDate = new("--from-date") { Description = "Start date (yyyy-MM-dd or ISO 8601 UTC, inclusive)." };
            private readonly Option<string?> _toDate = new("--to-date") { Description = "End date (yyyy-MM-dd or ISO 8601 UTC, inclusive for date-only)." };
            private readonly Option<string?> _search = new("--search") { Description = "Filter by keyword matching description, notes, dedupe key, or attachment paths." };
            private readonly Option<bool> _missingAttachments = new("--missing-attachments") { Description = "Only show transactions with no invoice, MT103, or voucher attached." };
            private readonly Option<int> _skip = new("--skip") { Description = "Number of transactions to skip for pagination (default 0).", DefaultValueFactory = _ => 0 };
            private readonly Option<int> _take = new("--take") { Description = "Maximum number of transactions (1-500, default 100).", DefaultValueFactory = _ => 100 };

            protected override IEnumerable<Option> CommandOptions() => [_entity, _account, _year, _month, _fromDate, _toDate, _search, _missingAttachments, _skip, _take];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListLedgerTransactionsAsync(
                    context.GetValue(_entity),
                    context.GetValue(_account),
                    context.GetValue(_year),
                    context.GetValue(_month),
                    context.GetValue(_take),
                    context.GetValue(_skip),
                    context.GetValue(_search),
                    CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_fromDate), "--from-date"),
                    CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_toDate), "--to-date"),
                    context.GetValue(_missingAttachments));

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (ListLedgerTransactionsResponse)result;
                output.WriteLine(
                    $"Transactions for #{CliParsingHelper.FmtInt(response.EntityId)} {response.EntityName}: showing {CliParsingHelper.FmtInt(response.Transactions.Count)} of {CliParsingHelper.FmtInt(response.TotalCount)} (skip {CliParsingHelper.FmtInt(response.Skip)}, take {CliParsingHelper.FmtInt(response.Take)})");
                foreach (var tx in response.Transactions)
                {
                    output.WriteLine(
                        $"#{CliParsingHelper.FmtInt(tx.Id)} [{CliParsingHelper.FmtDate(tx.TransactionTime)}] {tx.SourceAccountName ?? CliParsingHelper.FmtInt(tx.SourceAccountId)} -> {tx.DestinationAccountName ?? CliParsingHelper.FmtInt(tx.DestinationAccountId)} | {CliParsingHelper.FmtDecimal(tx.Amount)} {tx.SourceCurrency ?? string.Empty} | {tx.Description}");
                }
            }
        }

        private sealed class GetTxHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "get";
            protected override string Description => "Get full details of a single ledger transaction.";

            private readonly Option<int> _id = new("--id") { Description = "Transaction ID.", Required = true };

            protected override IEnumerable<Option> CommandOptions() => [_id];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.GetLedgerTransactionAsync(context.GetValue(_id));

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                WriteTransactionDetail(output, ((LedgerTransactionResponse)result).Transaction);
            }
        }

        private sealed class CreateTxHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create a new double-entry ledger transaction.";

            private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
            private readonly Option<string> _description = new("--description") { Description = "Transaction description.", Required = true };
            private readonly Option<int> _from = new("--from") { Description = "Source account ID.", Required = true };
            private readonly Option<int> _to = new("--to") { Description = "Destination account ID.", Required = true };
            private readonly Option<decimal> _amount = new("--amount") { Description = "Amount in source account currency.", Required = true };
            private readonly Option<decimal?> _rate = new("--rate") { Description = "Exchange rate (default: 1; mutually exclusive with --dest-amount)." };
            private readonly Option<decimal?> _destAmount = new("--dest-amount") { Description = "Destination account currency amount (mutually exclusive with --rate; automatically computes ExchangeRate = destAmount / amount)." };
            private readonly Option<string?> _time = new("--time") { Description = "Transaction date/time in ISO 8601 UTC (defaults to now)." };
            private readonly Option<string?> _notes = new("--notes") { Description = "Optional notes." };
            private readonly Option<string?> _notesFile = new("--notes-file") { Description = "Read notes text from a local UTF-8 file (mutually exclusive with --notes)." };
            private readonly Option<string?> _dedupeKey = new("--dedupe-key") { Description = "Optional unique idempotency key (e.g. bank reference or Paddle order ID) stored in the dedicated DedupeKey column." };
            private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Existing remote invoice vault path." };
            private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload." };
            private readonly Option<string?> _mt103Path = new("--mt103-path") { Description = "Existing remote MT103 vault path." };
            private readonly Option<string?> _mt103File = new("--mt103-file") { Description = "Local MT103 file to upload." };
            private readonly Option<string?> _voucherPath = new("--voucher-path") { Description = "Existing remote payment voucher vault path." };
            private readonly Option<string?> _voucherFile = new("--voucher-file") { Description = "Local payment voucher file to upload." };

            protected override IEnumerable<Option> CommandOptions() =>
            [
                _entity, _description, _from, _to, _amount, _rate, _destAmount, _time, _notes, _notesFile, _dedupeKey,
                _invoicePath, _invoiceFile, _mt103Path, _mt103File, _voucherPath, _voucherFile
            ];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
            {
                var amount = context.GetValue(_amount);
                var exchangeRate = ResolveExchangeRate(amount, context.GetValue(_rate), context.GetValue(_destAmount), defaultRate: 1m);
                var notesInline = context.GetValue(_notes);
                var notesFilePath = context.GetValue(_notesFile);
                if (notesInline != null && !string.IsNullOrWhiteSpace(notesFilePath))
                {
                    throw new ArgumentException("Specify either --notes or --notes-file, not both.");
                }

                var notes = !string.IsNullOrWhiteSpace(notesFilePath)
                    ? await ReadLocalTextFileAsync(notesFilePath, "--notes-file")
                    : notesInline;

                var invoicePath = await CliParsingHelper.ResolveUploadedPathAsync(
                    client, "ledger-invoice", context.GetValue(_invoiceFile), context.GetValue(_invoicePath));
                var mt103Path = await CliParsingHelper.ResolveUploadedPathAsync(
                    client, "ledger-mt103", context.GetValue(_mt103File), context.GetValue(_mt103Path));
                var voucherPath = await CliParsingHelper.ResolveUploadedPathAsync(
                    client, "ledger-voucher", context.GetValue(_voucherFile), context.GetValue(_voucherPath));

                var request = new SaveLedgerTransactionRequest
                {
                    Description = context.GetValue(_description)!,
                    Notes = notes,
                    SourceAccountId = context.GetValue(_from),
                    DestinationAccountId = context.GetValue(_to),
                    Amount = amount,
                    ExchangeRate = exchangeRate,
                    InvoicePath = invoicePath,
                    MT103Path = mt103Path,
                    PaymentVoucherPath = voucherPath,
                    TransactionTime = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_time), "--time"),
                    DedupeKey = context.GetValue(_dedupeKey)
                };

                return await client.CreateLedgerTransactionAsync(context.GetValue(_entity), request);
            }

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                output.WriteLine("Ledger transaction created.");
                WriteTransactionDetail(output, ((LedgerTransactionResponse)result).Transaction);
            }
        }

        private sealed class UpdateTxHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "update";
            protected override string Description => "Update an existing ledger transaction (unspecified fields are preserved).";

            private readonly Option<int> _id = new("--id") { Description = "Transaction ID.", Required = true };
            private readonly Option<string?> _description = new("--description") { Description = "Transaction description." };
            private readonly Option<int?> _from = new("--from") { Description = "Source account ID." };
            private readonly Option<int?> _to = new("--to") { Description = "Destination account ID." };
            private readonly Option<decimal?> _amount = new("--amount") { Description = "Amount in source account currency." };
            private readonly Option<decimal?> _rate = new("--rate") { Description = "Exchange rate (mutually exclusive with --dest-amount)." };
            private readonly Option<decimal?> _destAmount = new("--dest-amount") { Description = "Destination account currency amount (mutually exclusive with --rate; automatically computes ExchangeRate = destAmount / amount)." };
            private readonly Option<string?> _time = new("--time") { Description = "Transaction date/time in ISO 8601 UTC." };
            private readonly Option<string?> _notes = new("--notes") { Description = "Replace notes text." };
            private readonly Option<string?> _notesFile = new("--notes-file") { Description = "Replace notes text from a local UTF-8 file." };
            private readonly Option<string?> _appendNotes = new("--append-notes") { Description = "Append text to existing notes (separated by a blank line)." };
            private readonly Option<string?> _appendNotesFile = new("--append-notes-file") { Description = "Append UTF-8 file contents to existing notes (separated by a blank line)." };
            private readonly Option<bool> _clearNotes = new("--clear-notes") { Description = "Clear the notes field." };
            private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Existing remote invoice vault path." };
            private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload." };
            private readonly Option<bool> _clearInvoice = new("--clear-invoice") { Description = "Remove the invoice attachment." };
            private readonly Option<string?> _mt103Path = new("--mt103-path") { Description = "Existing remote MT103 vault path." };
            private readonly Option<string?> _mt103File = new("--mt103-file") { Description = "Local MT103 file to upload." };
            private readonly Option<bool> _clearMt103 = new("--clear-mt103") { Description = "Remove the MT103 attachment." };
            private readonly Option<string?> _voucherPath = new("--voucher-path") { Description = "Existing remote payment voucher vault path." };
            private readonly Option<string?> _voucherFile = new("--voucher-file") { Description = "Local payment voucher file to upload." };
            private readonly Option<bool> _clearVoucher = new("--clear-voucher") { Description = "Remove the payment voucher attachment." };
            private readonly Option<string?> _dedupeKey = new("--dedupe-key") { Description = "Set or update the unique idempotency key." };

            protected override IEnumerable<Option> CommandOptions() =>
            [
                _id, _description, _from, _to, _amount, _rate, _destAmount, _time,
                _notes, _notesFile, _appendNotes, _appendNotesFile, _clearNotes,
                _invoicePath, _invoiceFile, _clearInvoice,
                _mt103Path, _mt103File, _clearMt103,
                _voucherPath, _voucherFile, _clearVoucher,
                _dedupeKey
            ];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
            {
                var notesInline = context.GetValue(_notes);
                var notesFilePath = context.GetValue(_notesFile);
                var appendNotesInline = context.GetValue(_appendNotes);
                var appendNotesFilePath = context.GetValue(_appendNotesFile);
                var clearNotes = context.GetValue(_clearNotes);

                var notesModes =
                    (notesInline != null ? 1 : 0) +
                    (!string.IsNullOrWhiteSpace(notesFilePath) ? 1 : 0) +
                    (appendNotesInline != null ? 1 : 0) +
                    (!string.IsNullOrWhiteSpace(appendNotesFilePath) ? 1 : 0) +
                    (clearNotes ? 1 : 0);
                if (notesModes > 1)
                {
                    throw new ArgumentException(
                        "Specify at most one of --notes, --notes-file, --append-notes, --append-notes-file, or --clear-notes.");
                }

                var id = context.GetValue(_id);
                var existing = (await client.GetLedgerTransactionAsync(id)).Transaction;
                var effectiveAmount = context.GetValue(_amount) ?? existing.Amount;
                var effectiveRate = ResolveExchangeRate(
                    effectiveAmount,
                    context.GetValue(_rate),
                    context.GetValue(_destAmount),
                    defaultRate: existing.ExchangeRate);

                string? resolvedNotes;
                if (clearNotes)
                {
                    resolvedNotes = null;
                }
                else if (notesInline != null)
                {
                    resolvedNotes = notesInline;
                }
                else if (!string.IsNullOrWhiteSpace(notesFilePath))
                {
                    resolvedNotes = await ReadLocalTextFileAsync(notesFilePath, "--notes-file");
                }
                else if (appendNotesInline != null || !string.IsNullOrWhiteSpace(appendNotesFilePath))
                {
                    var addition = (appendNotesInline ?? await ReadLocalTextFileAsync(appendNotesFilePath!, "--append-notes-file")).Trim();
                    resolvedNotes = string.IsNullOrWhiteSpace(existing.Notes)
                        ? addition
                        : $"{existing.Notes.TrimEnd()}\n\n{addition}";
                }
                else
                {
                    resolvedNotes = existing.Notes;
                }

                var invoicePath = await CliParsingHelper.ResolveUploadedPathAsync(
                    client, "ledger-invoice", context.GetValue(_invoiceFile), context.GetValue(_invoicePath),
                    existing.InvoicePath, context.GetValue(_clearInvoice));
                var mt103Path = await CliParsingHelper.ResolveUploadedPathAsync(
                    client, "ledger-mt103", context.GetValue(_mt103File), context.GetValue(_mt103Path),
                    existing.MT103Path, context.GetValue(_clearMt103));
                var voucherPath = await CliParsingHelper.ResolveUploadedPathAsync(
                    client, "ledger-voucher", context.GetValue(_voucherFile), context.GetValue(_voucherPath),
                    existing.PaymentVoucherPath, context.GetValue(_clearVoucher));

                var request = new SaveLedgerTransactionRequest
                {
                    Description = context.GetValue(_description) ?? existing.Description,
                    Notes = resolvedNotes,
                    SourceAccountId = context.GetValue(_from) ?? existing.SourceAccountId,
                    DestinationAccountId = context.GetValue(_to) ?? existing.DestinationAccountId,
                    Amount = effectiveAmount,
                    ExchangeRate = effectiveRate,
                    InvoicePath = invoicePath,
                    MT103Path = mt103Path,
                    PaymentVoucherPath = voucherPath,
                    TransactionTime = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_time), "--time") ?? existing.TransactionTime,
                    DedupeKey = context.GetValue(_dedupeKey) ?? existing.DedupeKey
                };

                return await client.UpdateLedgerTransactionAsync(id, request);
            }

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                output.WriteLine("Ledger transaction updated.");
                WriteTransactionDetail(output, ((LedgerTransactionResponse)result).Transaction);
            }
        }

        private sealed class DeleteTxHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "delete";
            protected override string Description => "Delete a ledger transaction.";

            private readonly Option<int> _id = new("--id") { Description = "Transaction ID.", Required = true };

            protected override IEnumerable<Option> CommandOptions() => [_id];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.DeleteLedgerTransactionAsync(context.GetValue(_id));

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (AiurResponse)result;
                output.WriteLine(response.Message ?? "Transaction deleted.");
            }
        }

        private sealed class OcrTxHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "ocr";
            protected override string Description => "Inspect OCR extraction results for a ledger transaction.";

            private readonly Option<int> _id = new("--id") { Description = "Transaction ID.", Required = true };

            protected override IEnumerable<Option> CommandOptions() => [_id];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.GetLedgerTransactionOcrAsync(context.GetValue(_id));

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (TransactionOcrResultsResponse)result;
                output.WriteLine(
                    $"Transaction #{CliParsingHelper.FmtInt(response.TransactionId)} | Attempts: {CliParsingHelper.FmtInt(response.OcrAttemptCount)} | Empty: {CliParsingHelper.FmtInt(response.EmptyResultCount)}");
                if (response.Results.Count == 0)
                {
                    output.WriteLine("No OCR results recorded.");
                    return;
                }

                foreach (var item in response.Results)
                {
                    output.WriteLine($"--- {item.AttachmentType} ({CliParsingHelper.FmtDateTime(item.CreateTime)} UTC) ---");
                    output.WriteLine(string.IsNullOrWhiteSpace(item.PlainText) ? "(empty)" : item.PlainText);
                }
            }
        }
    }

    private sealed class SummaryHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "summary";
        protected override string Description => "Get balance sheet, income statement, burn rate, and runway analytics for a company entity.";

        private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
        private readonly Option<int?> _account = new("--account") { Description = "Optional filter account ID." };
        private readonly Option<int?> _year = new("--year") { Description = "Target year (defaults to current UTC year)." };
        private readonly Option<int?> _month = new("--month") { Description = "Optional target month (1-12)." };
        private readonly Option<string?> _fromDate = new("--from-date") { Description = "Custom start date (yyyy-MM-dd UTC, inclusive; requires --to-date)." };
        private readonly Option<string?> _toDate = new("--to-date") { Description = "Custom end date (yyyy-MM-dd UTC, inclusive; requires --from-date)." };
        private readonly Option<string?> _fx = new("--fx") { Description = "Optional FX rate overrides (e.g. USD=7.78,PLN=1.95)." };

        protected override IEnumerable<Option> CommandOptions() => [_entity, _account, _year, _month, _fromDate, _toDate, _fx];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetLedgerSummaryAsync(
                context.GetValue(_entity),
                context.GetValue(_account),
                context.GetValue(_year),
                context.GetValue(_month),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_fromDate), "--from-date"),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_toDate), "--to-date"),
                context.GetValue(_fx));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var s = (LedgerSummaryResponse)result;
            var period = s.FromDate != default && s.ToDate != default
                ? $"{CliParsingHelper.FmtDate(s.FromDate)} .. {CliParsingHelper.FmtDate(s.ToDate.AddDays(-1))}"
                : (s.Month.HasValue
                    ? $"{CliParsingHelper.FmtInt(s.Year)}-{s.Month.Value.ToString("D2", CultureInfo.InvariantCulture)}"
                    : CliParsingHelper.FmtInt(s.Year));
            output.WriteLine($"Ledger Summary: #{CliParsingHelper.FmtInt(s.EntityId)} {s.EntityName} ({s.BaseCurrency}) | Period: {period}");
            if (s.ExchangeRates.Count > 1)
            {
                var fxSummary = string.Join(", ", s.ExchangeRates
                    .Where(kv => !string.Equals(kv.Key, s.BaseCurrency, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => $"{kv.Key}={kv.Value.ToString("G", CultureInfo.InvariantCulture)}"));
                if (!string.IsNullOrEmpty(fxSummary))
                {
                    output.WriteLine($"  Exchange Rates:    {fxSummary} (to {s.BaseCurrency})");
                }
            }

            output.WriteLine($"  Total Assets:      {CliParsingHelper.FmtDecimal(s.TotalAssets)} {s.BaseCurrency}");
            output.WriteLine($"  Total Liabilities: {CliParsingHelper.FmtDecimal(s.TotalLiabilities)} {s.BaseCurrency}");
            output.WriteLine($"  Total Equity:      {CliParsingHelper.FmtDecimal(s.TotalEquity)} {s.BaseCurrency}");
            output.WriteLine($"  Revenue (Period):  {CliParsingHelper.FmtDecimal(s.RevenueForPeriod)} {s.BaseCurrency}");
            output.WriteLine($"  Expenses (Period): {CliParsingHelper.FmtDecimal(s.ExpensesForPeriod)} {s.BaseCurrency}");
            output.WriteLine($"  Net Income:        {CliParsingHelper.FmtDecimal(s.NetIncomeForPeriod)} {s.BaseCurrency}");
            output.WriteLine($"  Monthly Burn Rate: {CliParsingHelper.FmtDecimal(s.MonthlyBurnRate)} {s.BaseCurrency}");
            output.WriteLine($"  Runway (Months):   {(s.RunwayMonths.HasValue ? CliParsingHelper.FmtDecimal(s.RunwayMonths.Value) : "N/A")}");
            if (s.AccountId.HasValue)
            {
                output.WriteLine($"  Filtered Account #{CliParsingHelper.FmtInt(s.AccountId.Value)}: Balance={CliParsingHelper.FmtDecimal(s.FilteredAccountBalance)}, Inflow={CliParsingHelper.FmtDecimal(s.TotalInflow)}, Outflow={CliParsingHelper.FmtDecimal(s.TotalOutflow)}");
            }
        }
    }

    private sealed class TrialBalanceHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "trial-balance";
        protected override string Description => "Generate an audit-ready trial balance (opening, period inflow/outflow, closing) in original and base currency.";

        private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
        private readonly Option<int?> _year = new("--year") { Description = "Target year (defaults to current UTC year)." };
        private readonly Option<int?> _month = new("--month") { Description = "Optional target month (1-12)." };
        private readonly Option<string?> _fromDate = new("--from-date") { Description = "Custom start date (yyyy-MM-dd UTC, inclusive; requires --to-date)." };
        private readonly Option<string?> _toDate = new("--to-date") { Description = "Custom end date (yyyy-MM-dd UTC, inclusive; requires --from-date)." };
        private readonly Option<string?> _fx = new("--fx") { Description = "Optional FX rate overrides (e.g. USD=7.78,PLN=1.95)." };
        private readonly Option<bool> _activeOnly = new("--active-only") { Description = "Exclude archived accounts." };
        private readonly Option<string?> _outputFile = new("--output") { Description = "Optional local CSV file path to write the trial balance." };

        protected override IEnumerable<Option> CommandOptions() => [_entity, _year, _month, _fromDate, _toDate, _fx, _activeOnly, _outputFile];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var response = await client.GetLedgerTrialBalanceAsync(
                context.GetValue(_entity),
                context.GetValue(_year),
                context.GetValue(_month),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_fromDate), "--from-date"),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_toDate), "--to-date"),
                context.GetValue(_fx),
                includeArchived: !context.GetValue(_activeOnly));

            var outputPath = context.GetValue(_outputFile);
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                await WriteTrialBalanceCsvFileAsync(outputPath, response);
            }

            return response;
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var tb = (LedgerTrialBalanceResponse)result;
            output.WriteLine(
                $"Trial Balance: #{CliParsingHelper.FmtInt(tb.EntityId)} {tb.EntityName} ({tb.BaseCurrency}) | Period: {CliParsingHelper.FmtDate(tb.FromDate)} .. {CliParsingHelper.FmtDate(tb.ToDate.AddDays(-1))}");
            foreach (var r in tb.Rows)
            {
                output.WriteLine(
                    $"#{CliParsingHelper.FmtInt(r.AccountId),-4} [{r.AccountType,-9}] {r.AccountName,-36} | {r.Currency,-3} Open={CliParsingHelper.FmtDecimal(r.OpeningBalance),12} In={CliParsingHelper.FmtDecimal(r.PeriodInflow),12} Out={CliParsingHelper.FmtDecimal(r.PeriodOutflow),12} Close={CliParsingHelper.FmtDecimal(r.ClosingBalance),12} | {tb.BaseCurrency} Close={CliParsingHelper.FmtDecimal(r.ClosingBalanceInBase),12} (FX {r.ExchangeRateToBase.ToString("G", CultureInfo.InvariantCulture)})");
            }
        }
    }

    private sealed class ExportHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "export";
        protected override string Description => "Export full chronological audit journal transactions without pagination limits (CSV or --json).";

        private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
        private readonly Option<int?> _account = new("--account") { Description = "Filter by source or destination account ID." };
        private readonly Option<int?> _year = new("--year") { Description = "Filter by year (e.g. 2026)." };
        private readonly Option<int?> _month = new("--month") { Description = "Filter by month (1-12; requires --year)." };
        private readonly Option<string?> _fromDate = new("--from-date") { Description = "Start date (yyyy-MM-dd UTC, inclusive)." };
        private readonly Option<string?> _toDate = new("--to-date") { Description = "End date (yyyy-MM-dd UTC, inclusive)." };
        private readonly Option<string?> _search = new("--search") { Description = "Keyword filter." };
        private readonly Option<bool> _missingAttachments = new("--missing-attachments") { Description = "Only export transactions missing attachments." };
        private readonly Option<string?> _outputFile = new("--output") { Description = "Local CSV file path to write exported transactions (prints CSV to stdout if omitted)." };

        protected override IEnumerable<Option> CommandOptions() => [_entity, _account, _year, _month, _fromDate, _toDate, _search, _missingAttachments, _outputFile];

        private string? _lastOutputPath;

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var response = await client.ExportLedgerTransactionsAsync(
                context.GetValue(_entity),
                context.GetValue(_account),
                context.GetValue(_year),
                context.GetValue(_month),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_fromDate), "--from-date"),
                CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_toDate), "--to-date"),
                context.GetValue(_search),
                context.GetValue(_missingAttachments));

            _lastOutputPath = context.GetValue(_outputFile);
            if (!string.IsNullOrWhiteSpace(_lastOutputPath))
            {
                await WriteTransactionsCsvFileAsync(_lastOutputPath, response);
            }

            return response;
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ExportLedgerTransactionsResponse)result;
            if (!string.IsNullOrWhiteSpace(_lastOutputPath))
            {
                output.WriteLine(
                    $"Exported {CliParsingHelper.FmtInt(response.TotalCount)} transactions for #{CliParsingHelper.FmtInt(response.EntityId)} {response.EntityName} to {_lastOutputPath}");
            }
            else
            {
                output.Write(BuildTransactionsCsvContent(response.Transactions));
            }
        }
    }

    private sealed class ChartHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "chart";
        protected override string Description => "Get monthly inflow/outflow time series for a company entity.";

        private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
        private readonly Option<int?> _account = new("--account") { Description = "Optional filter account ID." };
        private readonly Option<int?> _year = new("--year") { Description = "Target year (defaults to current UTC year)." };

        protected override IEnumerable<Option> CommandOptions() => [_entity, _account, _year];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetLedgerChartAsync(context.GetValue(_entity), context.GetValue(_account), context.GetValue(_year));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var c = (LedgerChartResponse)result;
            output.WriteLine($"Monthly Cashflow ({CliParsingHelper.FmtInt(c.Year)}):");
            for (var i = 0; i < c.Labels.Count; i++)
            {
                var inflow = i < c.InflowData.Count ? c.InflowData[i] : 0m;
                var outflow = i < c.OutflowData.Count ? c.OutflowData[i] : 0m;
                output.WriteLine($"  {c.Labels[i],-8} In: {CliParsingHelper.FmtDecimal(inflow),14} | Out: {CliParsingHelper.FmtDecimal(outflow),14}");
            }
        }
    }

    private sealed class AssetTrendHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "asset-trend";
        protected override string Description => "Get monthly asset, liability, and net balance trend for a company entity.";

        private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
        private readonly Option<int?> _account = new("--account") { Description = "Optional filter account ID." };
        private readonly Option<int?> _year = new("--year") { Description = "Target year (defaults to current UTC year)." };

        protected override IEnumerable<Option> CommandOptions() => [_entity, _account, _year];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetLedgerAssetTrendAsync(context.GetValue(_entity), context.GetValue(_account), context.GetValue(_year));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var t = (LedgerAssetTrendResponse)result;
            output.WriteLine($"Asset Trend ({CliParsingHelper.FmtInt(t.Year)}):");
            for (var i = 0; i < t.Labels.Count; i++)
            {
                var asset = i < t.AssetData.Count && t.AssetData[i].HasValue ? CliParsingHelper.FmtDecimal(t.AssetData[i]!.Value) : "-";
                var liab = i < t.LiabilityData.Count && t.LiabilityData[i].HasValue ? CliParsingHelper.FmtDecimal(t.LiabilityData[i]!.Value) : "-";
                var net = i < t.NetData.Count && t.NetData[i].HasValue ? CliParsingHelper.FmtDecimal(t.NetData[i]!.Value) : "-";
                output.WriteLine($"  {t.Labels[i],-8} Assets: {asset,14} | Liabilities: {liab,14} | Net: {net,14}");
            }
        }
    }

    private sealed class DistributionHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "distribution";
        protected override string Description => "Get counterparty inflow/outflow distribution for a specific account.";

        private readonly Option<int> _entity = new("--entity") { Description = "Company entity ID.", Required = true };
        private readonly Option<int> _account = new("--account") { Description = "Account ID.", Required = true };
        private readonly Option<int?> _year = new("--year") { Description = "Target year (defaults to current UTC year)." };
        private readonly Option<int?> _month = new("--month") { Description = "Optional target month (1-12)." };

        protected override IEnumerable<Option> CommandOptions() => [_entity, _account, _year, _month];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetLedgerDistributionAsync(
                context.GetValue(_entity),
                context.GetValue(_account),
                context.GetValue(_year),
                context.GetValue(_month));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var d = (LedgerDistributionResponse)result;
            output.WriteLine($"Distribution for Account #{CliParsingHelper.FmtInt(d.AccountId)} ({CliParsingHelper.FmtInt(d.Year)}):");
            output.WriteLine("  Inflow:");
            foreach (var item in d.InflowDistribution)
            {
                output.WriteLine($"    {item.AccountName}: {CliParsingHelper.FmtDecimal(item.Amount)}");
            }

            output.WriteLine("  Outflow:");
            foreach (var item in d.OutflowDistribution)
            {
                output.WriteLine($"    {item.AccountName}: {CliParsingHelper.FmtDecimal(item.Amount)}");
            }
        }
    }

    private static void WriteTransactionDetail(TextWriter output, LedgerTransactionDto tx)
    {
        output.WriteLine($"ID:          #{CliParsingHelper.FmtInt(tx.Id)}");
        output.WriteLine($"Entity:      #{CliParsingHelper.FmtInt(tx.EntityId)}");
        output.WriteLine($"Time:        {CliParsingHelper.FmtDateTime(tx.TransactionTime)} UTC");
        output.WriteLine($"Description: {tx.Description}");
        output.WriteLine($"From:        #{CliParsingHelper.FmtInt(tx.SourceAccountId)} {tx.SourceAccountName ?? string.Empty} ({tx.SourceCurrency ?? "-"})");
        output.WriteLine($"To:          #{CliParsingHelper.FmtInt(tx.DestinationAccountId)} {tx.DestinationAccountName ?? string.Empty} ({tx.DestinationCurrency ?? "-"})");
        output.WriteLine($"Amount:      {CliParsingHelper.FmtDecimal(tx.Amount)} x {tx.ExchangeRate.ToString("G", CultureInfo.InvariantCulture)} = {CliParsingHelper.FmtDecimal(tx.ConvertedAmount)}");
        if (!string.IsNullOrWhiteSpace(tx.DedupeKey))
        {
            output.WriteLine($"DedupeKey:   {tx.DedupeKey}");
        }

        if (!string.IsNullOrWhiteSpace(tx.Notes))
        {
            output.WriteLine($"Notes:       {tx.Notes}");
        }

        if (!string.IsNullOrWhiteSpace(tx.InvoicePath))
        {
            output.WriteLine($"Invoice:     {FormatAttachmentSummary(tx.InvoicePath, tx.InvoiceUrl, tx.InvoiceSizeBytes, tx.InvoiceSha256)}");
        }

        if (!string.IsNullOrWhiteSpace(tx.MT103Path))
        {
            output.WriteLine($"MT103:       {FormatAttachmentSummary(tx.MT103Path, tx.MT103Url, tx.MT103SizeBytes, tx.MT103Sha256)}");
        }

        if (!string.IsNullOrWhiteSpace(tx.PaymentVoucherPath))
        {
            output.WriteLine($"Voucher:     {FormatAttachmentSummary(tx.PaymentVoucherPath, tx.PaymentVoucherUrl, tx.PaymentVoucherSizeBytes, tx.PaymentVoucherSha256)}");
        }
    }

    private static string FormatAttachmentSummary(string path, string? url, long? sizeBytes, string? sha256)
    {
        var meta = sizeBytes.HasValue && !string.IsNullOrWhiteSpace(sha256)
            ? $" [{sizeBytes.Value.ToString("N0", CultureInfo.InvariantCulture)} bytes, sha256:{sha256}]"
            : string.Empty;
        return $"{path}{meta} ({url ?? "-"})";
    }

    private static decimal ResolveExchangeRate(decimal amount, decimal? explicitRate, decimal? destAmount, decimal defaultRate)
    {
        if (explicitRate.HasValue && destAmount.HasValue)
        {
            throw new ArgumentException("Specify either --rate or --dest-amount, not both.");
        }

        if (destAmount.HasValue)
        {
            if (destAmount.Value <= 0)
            {
                throw new ArgumentException("--dest-amount must be greater than 0.");
            }

            if (amount <= 0)
            {
                throw new ArgumentException("--amount must be greater than 0 when using --dest-amount.");
            }

            return destAmount.Value / amount;
        }

        return explicitRate ?? defaultRate;
    }

    private static async Task<string> ReadLocalTextFileAsync(string filePath, string optionName)
    {
        if (!File.Exists(filePath))
        {
            throw new ArgumentException($"File for {optionName} does not exist: {filePath}");
        }

        return await File.ReadAllTextAsync(filePath);
    }

    private static async Task WriteTrialBalanceCsvFileAsync(string outputPath, LedgerTrialBalanceResponse tb)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",",
            "AccountId", "AccountName", "AccountType", "Currency", "IsArchived", "ExchangeRateToBase",
            "OpeningBalance", "PeriodInflow", "PeriodOutflow", "PeriodNetChange", "ClosingBalance",
            $"OpeningBalance ({tb.BaseCurrency})", $"PeriodInflow ({tb.BaseCurrency})",
            $"PeriodOutflow ({tb.BaseCurrency})", $"ClosingBalance ({tb.BaseCurrency})"));
        foreach (var r in tb.Rows)
        {
            sb.AppendLine(string.Join(",",
                r.AccountId.ToString(CultureInfo.InvariantCulture),
                CsvEscape(r.AccountName),
                CsvEscape(r.AccountType),
                CsvEscape(r.Currency),
                r.IsArchived ? "true" : "false",
                r.ExchangeRateToBase.ToString("G", CultureInfo.InvariantCulture),
                r.OpeningBalance.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodInflow.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodOutflow.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodNetChange.ToString("0.00", CultureInfo.InvariantCulture),
                r.ClosingBalance.ToString("0.00", CultureInfo.InvariantCulture),
                r.OpeningBalanceInBase.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodInflowInBase.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodOutflowInBase.ToString("0.00", CultureInfo.InvariantCulture),
                r.ClosingBalanceInBase.ToString("0.00", CultureInfo.InvariantCulture)));
        }

        await File.WriteAllTextAsync(outputPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static async Task WriteTransactionsCsvFileAsync(string outputPath, ExportLedgerTransactionsResponse export)
    {
        await File.WriteAllTextAsync(
            outputPath,
            BuildTransactionsCsvContent(export.Transactions),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string BuildTransactionsCsvContent(IReadOnlyList<LedgerTransactionDto> transactions)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",",
            "Id", "TransactionTimeUtc", "Description", "Notes", "DedupeKey",
            "SourceAccountId", "SourceAccountName", "SourceCurrency",
            "DestinationAccountId", "DestinationAccountName", "DestinationCurrency",
            "Amount", "ExchangeRate", "ConvertedAmount",
            "InvoicePath", "MT103Path", "PaymentVoucherPath"));
        foreach (var t in transactions)
        {
            sb.AppendLine(string.Join(",",
                t.Id.ToString(CultureInfo.InvariantCulture),
                t.TransactionTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                CsvEscape(t.Description),
                CsvEscape(t.Notes),
                CsvEscape(t.DedupeKey),
                t.SourceAccountId.ToString(CultureInfo.InvariantCulture),
                CsvEscape(t.SourceAccountName),
                CsvEscape(t.SourceCurrency),
                t.DestinationAccountId.ToString(CultureInfo.InvariantCulture),
                CsvEscape(t.DestinationAccountName),
                CsvEscape(t.DestinationCurrency),
                t.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                t.ExchangeRate.ToString("G", CultureInfo.InvariantCulture),
                t.ConvertedAmount.ToString("0.00", CultureInfo.InvariantCulture),
                CsvEscape(t.InvoicePath),
                CsvEscape(t.MT103Path),
                CsvEscape(t.PaymentVoucherPath)));
        }

        return sb.ToString();
    }

    private static string CsvEscape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }
}
