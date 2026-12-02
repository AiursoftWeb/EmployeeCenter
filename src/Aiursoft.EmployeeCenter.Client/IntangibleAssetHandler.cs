using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class IntangibleAssetHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "intangible";
    protected override string Description => "Manage intangible assets (domains, trademarks, licenses, accounts, patents).";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new MineHandler(env),
        new MyGetHandler(env),
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new AssignHandler(env),
        new DeleteHandler(env)
    ];

    private sealed class MineHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "mine";
        protected override string Description => "List public intangible assets and those assigned to you (passwords redacted).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListMyIntangibleAssetsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (MyIntangibleAssetsResponse)result;
            output.WriteLine($"Public Intangible Assets ({CliParsingHelper.FmtInt(response.PublicAssets.Count)}):");
            WriteAssetList(output, response.PublicAssets);
            output.WriteLine($"Assigned To Me ({CliParsingHelper.FmtInt(response.AssignedToMe.Count)}):");
            WriteAssetList(output, response.AssignedToMe);
        }
    }

    private sealed class MyGetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "my-get";
        protected override string Description => "View a public or assigned-to-you intangible asset (password redacted).";

        private readonly Option<Guid> _id = new("--id") { Description = "Intangible asset ID (GUID).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetMyIntangibleAssetAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((IntangibleAssetDetailResponse)result).Asset);
    }

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List all intangible assets (requires CanManageAssets).";

        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Filter by company entity ID." };
        private readonly Option<string?> _type = new("--type") { Description = "Filter by type (Domain, Trademark, Account, Software, License, Patent, Copyright, SocialMediaAccount, CloudServiceResource)." };
        private readonly Option<string?> _status = new("--status") { Description = "Filter by status (Applying, Active, Revoked, Running, Suspended)." };
        private readonly Option<string?> _assigneeId = new("--assignee-id") { Description = "Filter by assignee user ID." };
        private readonly Option<string?> _search = new("--search") { Description = "Search by name, supplier, or filing number." };
        protected override IEnumerable<Option> CommandOptions() => [_companyEntityId, _type, _status, _assigneeId, _search];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListIntangibleAssetsAsync(
                context.GetValue(_companyEntityId),
                context.GetValue(_type),
                context.GetValue(_status),
                context.GetValue(_assigneeId),
                context.GetValue(_search));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetList(output, ((IntangibleAssetListResponse)result).Assets);
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of an intangible asset (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Intangible asset ID (GUID).", Required = true };
        private readonly Option<bool> _includePassword = new("--include-password") { Description = "Include plaintext password in output." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _includePassword];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetIntangibleAssetAsync(context.GetValue(_id), context.GetValue(_includePassword));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((IntangibleAssetDetailResponse)result).Asset);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create an intangible asset (requires CanManageAssets).";

        private readonly Option<string> _name = new("--name") { Description = "Asset name.", Required = true };
        private readonly Option<string> _type = new("--type") { Description = "Asset type (default: Domain).", DefaultValueFactory = _ => "Domain" };
        private readonly Option<string> _status = new("--status") { Description = "Asset status (default: Active).", DefaultValueFactory = _ => "Active" };
        private readonly Option<string?> _supplier = new("--supplier") { Description = "Supplier/registrar." };
        private readonly Option<string?> _account = new("--account") { Description = "Management account." };
        private readonly Option<string?> _password = new("--password") { Description = "Management password." };
        private readonly Option<string?> _managementUrl = new("--management-url") { Description = "Management console URL." };
        private readonly Option<string?> _filingNumber = new("--filing-number") { Description = "Filing/registration number." };
        private readonly Option<string?> _filingSubject = new("--filing-subject") { Description = "Filing subject." };
        private readonly Option<string?> _filingQueryMethod = new("--filing-query-method") { Description = "How to query filing status." };
        private readonly Option<string?> _registrationDate = new("--registration-date") { Description = "Registration date (ISO 8601)." };
        private readonly Option<string?> _expirationDate = new("--expiration-date") { Description = "Expiration date (ISO 8601)." };
        private readonly Option<decimal?> _purchasePrice = new("--purchase-price") { Description = "Purchase price." };
        private readonly Option<string> _currency = new("--currency") { Description = "Currency code (default: CNY).", DefaultValueFactory = _ => "CNY" };
        private readonly Option<string?> _trademarkFile = new("--trademark-file") { Description = "Local trademark image to upload." };
        private readonly Option<string?> _trademarkPath = new("--trademark-path") { Description = "Remote trademark image path." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Remote invoice path." };
        private readonly Option<string?> _certificateFile = new("--certificate-file") { Description = "Local certificate file to upload." };
        private readonly Option<string?> _certificatePath = new("--certificate-path") { Description = "Remote certificate path." };
        private readonly Option<bool> _isPublic = new("--public") { Description = "Make visible to all employees." };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Company entity ID." };
        private readonly Option<string?> _assigneeId = new("--assignee-id") { Description = "Assignee user ID." };
        private readonly Option<string?> _description = new("--description") { Description = "Description." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _name, _type, _status, _supplier, _account, _password, _managementUrl, _filingNumber,
            _filingSubject, _filingQueryMethod, _registrationDate, _expirationDate, _purchasePrice,
            _currency, _trademarkFile, _trademarkPath, _invoiceFile, _invoicePath, _certificateFile,
            _certificatePath, _isPublic, _companyEntityId, _assigneeId, _description
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var trademarkUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "intangible-trademark", context.GetValue(_trademarkFile), context.GetValue(_trademarkPath));
            var invoiceUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "intangible-invoice", context.GetValue(_invoiceFile), context.GetValue(_invoicePath));
            var certUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "intangible-certificate", context.GetValue(_certificateFile), context.GetValue(_certificatePath));

            return await client.CreateIntangibleAssetAsync(new CreateIntangibleAssetRequest
            {
                Name = context.GetValue(_name)!,
                Type = context.GetValue(_type) ?? "Domain",
                Status = context.GetValue(_status) ?? "Active",
                Supplier = context.GetValue(_supplier),
                Account = context.GetValue(_account),
                Password = context.GetValue(_password),
                ManagementUrl = context.GetValue(_managementUrl),
                FilingNumber = context.GetValue(_filingNumber),
                FilingSubject = context.GetValue(_filingSubject),
                FilingQueryMethod = context.GetValue(_filingQueryMethod),
                RegistrationDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_registrationDate), "--registration-date"),
                ExpirationDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_expirationDate), "--expiration-date"),
                PurchasePrice = context.GetValue(_purchasePrice),
                Currency = context.GetValue(_currency) ?? "CNY",
                TrademarkImageUrl = trademarkUrl,
                InvoiceFileUrl = invoiceUrl,
                RegistrationCertificateUrl = certUrl,
                IsPublic = context.GetValue(_isPublic),
                CompanyEntityId = context.GetValue(_companyEntityId),
                AssigneeId = context.GetValue(_assigneeId),
                Description = context.GetValue(_description)
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((IntangibleAssetDetailResponse)result).Asset);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update an intangible asset (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Intangible asset ID (GUID).", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Asset name." };
        private readonly Option<string?> _type = new("--type") { Description = "Asset type." };
        private readonly Option<string?> _status = new("--status") { Description = "Asset status." };
        private readonly Option<string?> _supplier = new("--supplier") { Description = "Supplier." };
        private readonly Option<string?> _account = new("--account") { Description = "Management account." };
        private readonly Option<string?> _password = new("--password") { Description = "New password (omit to keep existing)." };
        private readonly Option<bool> _clearPassword = new("--clear-password") { Description = "Clear stored password." };
        private readonly Option<string?> _managementUrl = new("--management-url") { Description = "Management URL." };
        private readonly Option<string?> _filingNumber = new("--filing-number") { Description = "Filing number." };
        private readonly Option<string?> _filingSubject = new("--filing-subject") { Description = "Filing subject." };
        private readonly Option<string?> _filingQueryMethod = new("--filing-query-method") { Description = "Filing query method." };
        private readonly Option<string?> _registrationDate = new("--registration-date") { Description = "Registration date (ISO 8601)." };
        private readonly Option<string?> _expirationDate = new("--expiration-date") { Description = "Expiration date (ISO 8601)." };
        private readonly Option<decimal?> _purchasePrice = new("--purchase-price") { Description = "Purchase price." };
        private readonly Option<string?> _currency = new("--currency") { Description = "Currency code." };
        private readonly Option<string?> _trademarkFile = new("--trademark-file") { Description = "Local trademark image to upload." };
        private readonly Option<string?> _trademarkPath = new("--trademark-path") { Description = "Remote trademark image path." };
        private readonly Option<bool> _clearTrademark = new("--clear-trademark") { Description = "Clear trademark image." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Remote invoice path." };
        private readonly Option<bool> _clearInvoice = new("--clear-invoice") { Description = "Clear invoice file." };
        private readonly Option<string?> _certificateFile = new("--certificate-file") { Description = "Local certificate file to upload." };
        private readonly Option<string?> _certificatePath = new("--certificate-path") { Description = "Remote certificate path." };
        private readonly Option<bool> _clearCertificate = new("--clear-certificate") { Description = "Clear certificate file." };
        private readonly Option<bool?> _isPublic = new("--public") { Description = "Set visibility (true/false)." };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Company entity ID." };
        private readonly Option<string?> _assigneeId = new("--assignee-id") { Description = "Assignee user ID." };
        private readonly Option<string?> _description = new("--description") { Description = "Description." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _name, _type, _status, _supplier, _account, _password, _clearPassword, _managementUrl,
            _filingNumber, _filingSubject, _filingQueryMethod, _registrationDate, _expirationDate, _purchasePrice,
            _currency, _trademarkFile, _trademarkPath, _clearTrademark, _invoiceFile, _invoicePath, _clearInvoice,
            _certificateFile, _certificatePath, _clearCertificate, _isPublic, _companyEntityId, _assigneeId, _description
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetIntangibleAssetAsync(id)).Asset;

            var trademarkUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "intangible-trademark", context.GetValue(_trademarkFile), context.GetValue(_trademarkPath), existing.TrademarkImageUrl, context.GetValue(_clearTrademark));
            var invoiceUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "intangible-invoice", context.GetValue(_invoiceFile), context.GetValue(_invoicePath), existing.InvoiceFileUrl, context.GetValue(_clearInvoice));
            var certUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "intangible-certificate", context.GetValue(_certificateFile), context.GetValue(_certificatePath), existing.RegistrationCertificateUrl, context.GetValue(_clearCertificate));

            var suppliedPassword = context.GetValue(_password);
            var clearPassword = context.GetValue(_clearPassword);
            var keepExistingPassword = suppliedPassword == null && !clearPassword;

            return await client.UpdateIntangibleAssetAsync(id, new UpdateIntangibleAssetRequest
            {
                Name = context.GetValue(_name) ?? existing.Name,
                Type = context.GetValue(_type) ?? existing.Type,
                Status = context.GetValue(_status) ?? existing.Status,
                Supplier = context.GetValue(_supplier) ?? existing.Supplier,
                Account = context.GetValue(_account) ?? existing.Account,
                Password = clearPassword ? null : suppliedPassword,
                KeepExistingPassword = keepExistingPassword,
                ManagementUrl = context.GetValue(_managementUrl) ?? existing.ManagementUrl,
                FilingNumber = context.GetValue(_filingNumber) ?? existing.FilingNumber,
                FilingSubject = context.GetValue(_filingSubject) ?? existing.FilingSubject,
                FilingQueryMethod = context.GetValue(_filingQueryMethod) ?? existing.FilingQueryMethod,
                RegistrationDate = context.GetValue(_registrationDate) != null
                    ? CliParsingHelper.ParseUtcDateTime(context.GetValue(_registrationDate)!, "--registration-date")
                    : existing.RegistrationDate,
                ExpirationDate = context.GetValue(_expirationDate) != null
                    ? CliParsingHelper.ParseUtcDateTime(context.GetValue(_expirationDate)!, "--expiration-date")
                    : existing.ExpirationDate,
                PurchasePrice = context.GetValue(_purchasePrice) ?? existing.PurchasePrice,
                Currency = context.GetValue(_currency) ?? existing.Currency,
                TrademarkImageUrl = trademarkUrl,
                InvoiceFileUrl = invoiceUrl,
                RegistrationCertificateUrl = certUrl,
                IsPublic = context.GetValue(_isPublic) ?? existing.IsPublic,
                CompanyEntityId = context.GetValue(_companyEntityId) ?? existing.CompanyEntityId,
                AssigneeId = context.GetValue(_assigneeId) ?? existing.AssigneeId,
                Description = context.GetValue(_description) ?? existing.Description
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((IntangibleAssetDetailResponse)result).Asset);
    }

    private sealed class AssignHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "assign";
        protected override string Description => "Assign an intangible asset to a user (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Intangible asset ID (GUID).", Required = true };
        private readonly Option<string> _assigneeId = new("--assignee-id") { Description = "Assignee user ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id, _assigneeId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.AssignIntangibleAssetAsync(context.GetValue(_id), context.GetValue(_assigneeId)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((IntangibleAssetDetailResponse)result).Asset);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete an intangible asset (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Intangible asset ID (GUID).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteIntangibleAssetAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Intangible asset deleted.");
    }

    private static void WriteAssetList(TextWriter output, List<IntangibleAssetDto> assets)
    {
        if (assets.Count == 0)
        {
            output.WriteLine("  (none)");
            return;
        }

        foreach (var a in assets)
        {
            output.WriteLine(
                $"  {a.Id}  [{a.Type}/{a.Status}] {a.Name} | Public: {a.IsPublic} | Assignee: {a.AssigneeDisplayName ?? "-"} | Exp: {(a.ExpirationDate.HasValue ? CliParsingHelper.FmtDate(a.ExpirationDate.Value) : "-")}");
        }
    }

    private static void WriteDetail(TextWriter output, IntangibleAssetDto a)
    {
        output.WriteLine($"Intangible Asset: {a.Name} ({a.Id})");
        output.WriteLine($"Type: {a.Type} | Status: {a.Status} | Public: {a.IsPublic}");
        if (!string.IsNullOrWhiteSpace(a.Supplier)) output.WriteLine($"Supplier: {a.Supplier}");
        if (!string.IsNullOrWhiteSpace(a.Account)) output.WriteLine($"Account: {a.Account}");
        if (!string.IsNullOrEmpty(a.Password))
        {
            output.WriteLine($"Password: {a.Password}");
        }
        else if (a.HasPassword)
        {
            output.WriteLine("Password: [hidden] (pass --include-password with admin permissions to reveal)");
        }

        if (!string.IsNullOrWhiteSpace(a.ManagementUrl)) output.WriteLine($"Management URL: {a.ManagementUrl}");
        if (!string.IsNullOrWhiteSpace(a.FilingNumber)) output.WriteLine($"Filing Number: {a.FilingNumber}");
        if (a.PurchasePrice.HasValue) output.WriteLine($"Price: {CliParsingHelper.FmtDecimal(a.PurchasePrice.Value)} {a.Currency}");
        if (a.ExpirationDate.HasValue) output.WriteLine($"Expiration: {CliParsingHelper.FmtDate(a.ExpirationDate.Value)}");
        output.WriteLine($"Assignee: {a.AssigneeDisplayName ?? "-"}");
        if (!string.IsNullOrWhiteSpace(a.CompanyEntityName)) output.WriteLine($"Company: {a.CompanyEntityName}");
    }
}
