using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class CompanyHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "company";
    protected override string Description => "Manage company legal entities, audit logs, and invoice drafts.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env),
        new LogsHandler(env),
        new InvoiceDraftHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List all company entities.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListCompanyEntitiesAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ListCompanyEntitiesResponse)result;
            if (response.Entities.Count == 0)
            {
                output.WriteLine("No company entities found.");
                return;
            }

            foreach (var entity in response.Entities)
            {
                var ledgerTag = entity.CreateLedger ? " [Ledger]" : string.Empty;
                var currency = string.IsNullOrWhiteSpace(entity.BaseCurrency) ? "-" : entity.BaseCurrency;
                output.WriteLine(
                    $"#{CliParsingHelper.FmtInt(entity.Id)}  {entity.CompanyName} ({entity.EntityCode}) | Currency: {currency}{ledgerTag}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get details of a single company entity.";

        private readonly Option<int> _id = new("--id")
        {
            Description = "Company entity ID.",
            Required = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetCompanyEntityAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            WriteCompanyEntityDetail(output, (CompanyEntityResponse)result);
        }
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a new company entity.";

        private readonly Option<string> _name = new("--name") { Description = "Company legal name.", Required = true };
        private readonly Option<string> _code = new("--code") { Description = "Tax ID / USCC / entity code.", Required = true };
        private readonly Option<string?> _englishName = new("--english-name") { Description = "English legal name." };
        private readonly Option<string?> _ciNumber = new("--ci-number") { Description = "Company incorporation / CI number." };
        private readonly Option<string?> _registeredAddress = new("--registered-address") { Description = "Registered address." };
        private readonly Option<string?> _officeAddress = new("--office-address") { Description = "Office address." };
        private readonly Option<string?> _zipCode = new("--zip-code") { Description = "Postal / ZIP code." };
        private readonly Option<string?> _legalRep = new("--legal-rep") { Description = "Legal representative." };
        private readonly Option<string?> _legalRepLegalName = new("--legal-rep-legal-name") { Description = "Legal representative legal name." };
        private readonly Option<string?> _companyType = new("--company-type") { Description = "Company type." };
        private readonly Option<string?> _establishmentDate = new("--establishment-date") { Description = "Establishment date (yyyy-MM-dd)." };
        private readonly Option<string?> _expiryDate = new("--expiry-date") { Description = "License expiry date (yyyy-MM-dd)." };
        private readonly Option<string?> _bankName = new("--bank-name") { Description = "Bank name." };
        private readonly Option<string?> _bankAccount = new("--bank-account") { Description = "Bank account number." };
        private readonly Option<string?> _bankAccountName = new("--bank-account-name") { Description = "Bank account holder name." };
        private readonly Option<string?> _swiftCode = new("--swift-code") { Description = "SWIFT / BIC code." };
        private readonly Option<string?> _bankCode = new("--bank-code") { Description = "Bank clearing code." };
        private readonly Option<string?> _bankAddress = new("--bank-address") { Description = "Bank address." };
        private readonly Option<string?> _logoPath = new("--logo-path") { Description = "Existing remote logo path." };
        private readonly Option<string?> _logoFile = new("--logo-file") { Description = "Local logo file to upload." };
        private readonly Option<string?> _sealPath = new("--seal-path") { Description = "Existing remote seal path." };
        private readonly Option<string?> _sealFile = new("--seal-file") { Description = "Local seal file to upload." };
        private readonly Option<string?> _licensePath = new("--license-path") { Description = "Existing remote business license path." };
        private readonly Option<string?> _licenseFile = new("--license-file") { Description = "Local business license file to upload." };
        private readonly Option<string?> _certPath = new("--cert-path") { Description = "Existing remote organization certificate path." };
        private readonly Option<string?> _certFile = new("--cert-file") { Description = "Local organization certificate file to upload." };
        private readonly Option<string?> _registeredCapital = new("--registered-capital") { Description = "Registered capital." };
        private readonly Option<string?> _operationStatus = new("--operation-status") { Description = "Operation status." };
        private readonly Option<string?> _scrLocation = new("--scr-location") { Description = "SCR location." };
        private readonly Option<string?> _companySecretary = new("--company-secretary") { Description = "Company secretary." };
        private readonly Option<string> _currency = new("--currency") { Description = "Base currency (default: CNY).", DefaultValueFactory = _ => "CNY" };
        private readonly Option<bool> _createLedger = new("--create-ledger") { Description = "Enable double-entry ledger for this entity." };
        private readonly Option<string?> _lockedBefore = new("--locked-before") { Description = "Optional accounting lock date (yyyy-MM-dd UTC). Transactions before this date cannot be modified." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _name, _code, _englishName, _ciNumber, _registeredAddress, _officeAddress, _zipCode,
            _legalRep, _legalRepLegalName, _companyType, _establishmentDate, _expiryDate,
            _bankName, _bankAccount, _bankAccountName, _swiftCode, _bankCode, _bankAddress,
            _logoPath, _logoFile, _sealPath, _sealFile, _licensePath, _licenseFile, _certPath, _certFile,
            _registeredCapital, _operationStatus, _scrLocation, _companySecretary, _currency, _createLedger, _lockedBefore
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var logoPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-file", context.GetValue(_logoFile), context.GetValue(_logoPath));
            var sealPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-file", context.GetValue(_sealFile), context.GetValue(_sealPath));
            var licensePath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-cert", context.GetValue(_licenseFile), context.GetValue(_licensePath));
            var certPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-cert", context.GetValue(_certFile), context.GetValue(_certPath));

            var request = new SaveCompanyEntityRequest
            {
                CompanyName = context.GetValue(_name)!,
                CompanyNameEnglish = context.GetValue(_englishName),
                EntityCode = context.GetValue(_code)!,
                CINumber = context.GetValue(_ciNumber),
                RegisteredAddress = context.GetValue(_registeredAddress),
                OfficeAddress = context.GetValue(_officeAddress),
                ZipCode = context.GetValue(_zipCode),
                LegalRepresentative = context.GetValue(_legalRep),
                LegalRepresentativeLegalName = context.GetValue(_legalRepLegalName),
                CompanyType = context.GetValue(_companyType),
                EstablishmentDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_establishmentDate), "--establishment-date"),
                ExpiryDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_expiryDate), "--expiry-date"),
                BankName = context.GetValue(_bankName),
                BankAccount = context.GetValue(_bankAccount),
                BankAccountName = context.GetValue(_bankAccountName),
                SwiftCode = context.GetValue(_swiftCode),
                BankCode = context.GetValue(_bankCode),
                BankAddress = context.GetValue(_bankAddress),
                LogoPath = logoPath,
                SealPath = sealPath,
                LicensePath = licensePath,
                OrganizationCertificatePath = certPath,
                RegisteredCapital = context.GetValue(_registeredCapital),
                OperationStatus = context.GetValue(_operationStatus),
                SCRLocation = context.GetValue(_scrLocation),
                CompanySecretary = context.GetValue(_companySecretary),
                BaseCurrency = context.GetValue(_currency) ?? "CNY",
                CreateLedger = context.GetValue(_createLedger),
                LockedBeforeDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_lockedBefore), "--locked-before")
            };

            return await client.CreateCompanyEntityAsync(request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            output.WriteLine("Company entity created.");
            WriteCompanyEntityDetail(output, (CompanyEntityResponse)result);
        }
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update an existing company entity (unspecified fields are preserved).";

        private readonly Option<int> _id = new("--id") { Description = "Company entity ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Company legal name." };
        private readonly Option<string?> _code = new("--code") { Description = "Tax ID / USCC / entity code." };
        private readonly Option<string?> _englishName = new("--english-name") { Description = "English legal name." };
        private readonly Option<string?> _ciNumber = new("--ci-number") { Description = "Company incorporation / CI number." };
        private readonly Option<string?> _registeredAddress = new("--registered-address") { Description = "Registered address." };
        private readonly Option<string?> _officeAddress = new("--office-address") { Description = "Office address." };
        private readonly Option<string?> _zipCode = new("--zip-code") { Description = "Postal / ZIP code." };
        private readonly Option<string?> _legalRep = new("--legal-rep") { Description = "Legal representative." };
        private readonly Option<string?> _legalRepLegalName = new("--legal-rep-legal-name") { Description = "Legal representative legal name." };
        private readonly Option<string?> _companyType = new("--company-type") { Description = "Company type." };
        private readonly Option<string?> _establishmentDate = new("--establishment-date") { Description = "Establishment date (yyyy-MM-dd)." };
        private readonly Option<string?> _expiryDate = new("--expiry-date") { Description = "License expiry date (yyyy-MM-dd)." };
        private readonly Option<string?> _bankName = new("--bank-name") { Description = "Bank name." };
        private readonly Option<string?> _bankAccount = new("--bank-account") { Description = "Bank account number." };
        private readonly Option<string?> _bankAccountName = new("--bank-account-name") { Description = "Bank account holder name." };
        private readonly Option<string?> _swiftCode = new("--swift-code") { Description = "SWIFT / BIC code." };
        private readonly Option<string?> _bankCode = new("--bank-code") { Description = "Bank clearing code." };
        private readonly Option<string?> _bankAddress = new("--bank-address") { Description = "Bank address." };
        private readonly Option<string?> _logoPath = new("--logo-path") { Description = "Existing remote logo path." };
        private readonly Option<string?> _logoFile = new("--logo-file") { Description = "Local logo file to upload." };
        private readonly Option<string?> _sealPath = new("--seal-path") { Description = "Existing remote seal path." };
        private readonly Option<string?> _sealFile = new("--seal-file") { Description = "Local seal file to upload." };
        private readonly Option<string?> _licensePath = new("--license-path") { Description = "Existing remote business license path." };
        private readonly Option<string?> _licenseFile = new("--license-file") { Description = "Local business license file to upload." };
        private readonly Option<string?> _certPath = new("--cert-path") { Description = "Existing remote organization certificate path." };
        private readonly Option<string?> _certFile = new("--cert-file") { Description = "Local organization certificate file to upload." };
        private readonly Option<string?> _registeredCapital = new("--registered-capital") { Description = "Registered capital." };
        private readonly Option<string?> _operationStatus = new("--operation-status") { Description = "Operation status." };
        private readonly Option<string?> _scrLocation = new("--scr-location") { Description = "SCR location." };
        private readonly Option<string?> _companySecretary = new("--company-secretary") { Description = "Company secretary." };
        private readonly Option<string?> _currency = new("--currency") { Description = "Base currency." };
        private readonly Option<bool?> _createLedger = new("--create-ledger") { Description = "Enable or disable double-entry ledger (true/false)." };
        private readonly Option<string?> _lockedBefore = new("--locked-before") { Description = "Set accounting lock date (yyyy-MM-dd UTC)." };
        private readonly Option<bool> _clearLockedBefore = new("--clear-locked-before") { Description = "Remove the accounting lock date." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _name, _code, _englishName, _ciNumber, _registeredAddress, _officeAddress, _zipCode,
            _legalRep, _legalRepLegalName, _companyType, _establishmentDate, _expiryDate,
            _bankName, _bankAccount, _bankAccountName, _swiftCode, _bankCode, _bankAddress,
            _logoPath, _logoFile, _sealPath, _sealFile, _licensePath, _licenseFile, _certPath, _certFile,
            _registeredCapital, _operationStatus, _scrLocation, _companySecretary, _currency, _createLedger, _lockedBefore, _clearLockedBefore
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetCompanyEntityAsync(id)).Entity;

            var logoPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-file", context.GetValue(_logoFile), context.GetValue(_logoPath), existing.LogoPath);
            var sealPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-file", context.GetValue(_sealFile), context.GetValue(_sealPath), existing.SealPath);
            var licensePath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-cert", context.GetValue(_licenseFile), context.GetValue(_licensePath), existing.LicensePath);
            var certPath = await CliParsingHelper.ResolveUploadedPathAsync(
                client, "company-cert", context.GetValue(_certFile), context.GetValue(_certPath), existing.OrganizationCertificatePath);

            var request = new SaveCompanyEntityRequest
            {
                CompanyName = context.GetValue(_name) ?? existing.CompanyName,
                CompanyNameEnglish = context.GetValue(_englishName) ?? existing.CompanyNameEnglish,
                EntityCode = context.GetValue(_code) ?? existing.EntityCode,
                CINumber = context.GetValue(_ciNumber) ?? existing.CINumber,
                RegisteredAddress = context.GetValue(_registeredAddress) ?? existing.RegisteredAddress,
                OfficeAddress = context.GetValue(_officeAddress) ?? existing.OfficeAddress,
                ZipCode = context.GetValue(_zipCode) ?? existing.ZipCode,
                LegalRepresentative = context.GetValue(_legalRep) ?? existing.LegalRepresentative,
                LegalRepresentativeLegalName = context.GetValue(_legalRepLegalName) ?? existing.LegalRepresentativeLegalName,
                CompanyType = context.GetValue(_companyType) ?? existing.CompanyType,
                EstablishmentDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_establishmentDate), "--establishment-date") ?? existing.EstablishmentDate,
                ExpiryDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_expiryDate), "--expiry-date") ?? existing.ExpiryDate,
                BankName = context.GetValue(_bankName) ?? existing.BankName,
                BankAccount = context.GetValue(_bankAccount) ?? existing.BankAccount,
                BankAccountName = context.GetValue(_bankAccountName) ?? existing.BankAccountName,
                SwiftCode = context.GetValue(_swiftCode) ?? existing.SwiftCode,
                BankCode = context.GetValue(_bankCode) ?? existing.BankCode,
                BankAddress = context.GetValue(_bankAddress) ?? existing.BankAddress,
                LogoPath = logoPath,
                SealPath = sealPath,
                LicensePath = licensePath,
                OrganizationCertificatePath = certPath,
                RegisteredCapital = context.GetValue(_registeredCapital) ?? existing.RegisteredCapital,
                OperationStatus = context.GetValue(_operationStatus) ?? existing.OperationStatus,
                SCRLocation = context.GetValue(_scrLocation) ?? existing.SCRLocation,
                CompanySecretary = context.GetValue(_companySecretary) ?? existing.CompanySecretary,
                BaseCurrency = context.GetValue(_currency) ?? existing.BaseCurrency ?? "CNY",
                CreateLedger = context.GetValue(_createLedger) ?? existing.CreateLedger,
                LockedBeforeDate = context.GetValue(_clearLockedBefore)
                    ? null
                    : (CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_lockedBefore), "--locked-before") ?? existing.LockedBeforeDate)
            };

            return await client.UpdateCompanyEntityAsync(id, request);
        }

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            output.WriteLine("Company entity updated.");
            WriteCompanyEntityDetail(output, (CompanyEntityResponse)result);
        }
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a company entity (fails if referenced by employees, contracts, assets, servers, or accounts).";

        private readonly Option<int> _id = new("--id")
        {
            Description = "Company entity ID.",
            Required = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteCompanyEntityAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (AiurResponse)result;
            output.WriteLine(response.Message ?? "Company entity deleted.");
        }
    }

    private sealed class LogsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "logs";
        protected override string Description => "List audit logs for a company entity.";

        private readonly Option<int> _id = new("--id")
        {
            Description = "Company entity ID.",
            Required = true
        };

        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetCompanyEntityLogsAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (CompanyEntityLogsResponse)result;
            if (response.Logs.Count == 0)
            {
                output.WriteLine("No audit logs found.");
                return;
            }

            foreach (var log in response.Logs)
            {
                var actor = log.UserDisplayName ?? log.UserName ?? log.UserId;
                output.WriteLine(
                    $"[{CliParsingHelper.FmtDateTime(log.LogTime)} UTC] {log.Action} by {actor}" +
                    (string.IsNullOrWhiteSpace(log.Details) ? string.Empty : $" — {log.Details}"));
            }
        }
    }

    private sealed class InvoiceDraftHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "invoice-draft";
        protected override string Description => "Generate an invoice draft pre-filled from seller and optional buyer company entities.";

        private readonly Option<int> _sellerId = new("--seller-id")
        {
            Description = "Seller company entity ID.",
            Required = true
        };

        private readonly Option<int?> _buyerId = new("--buyer-id")
        {
            Description = "Optional buyer company entity ID."
        };

        protected override IEnumerable<Option> CommandOptions() => [_sellerId, _buyerId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetInvoiceDraftAsync(context.GetValue(_sellerId), context.GetValue(_buyerId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var draft = (InvoiceDraftResponse)result;
            output.WriteLine($"Invoice No: {draft.InvoiceNo}");
            output.WriteLine($"Date:       {CliParsingHelper.FmtDate(draft.Date)}");
            output.WriteLine($"Currency:   {draft.Currency}");
            output.WriteLine($"Seller:     #{CliParsingHelper.FmtInt(draft.SellerId)} {draft.SellerName} ({draft.SellerEntityCode ?? "-"})");
            if (draft.BuyerId.HasValue)
            {
                output.WriteLine($"Buyer:      #{CliParsingHelper.FmtInt(draft.BuyerId.Value)} {draft.BuyerName} ({draft.BuyerEntityCode ?? "-"})");
            }

            if (!string.IsNullOrWhiteSpace(draft.BankName) || !string.IsNullOrWhiteSpace(draft.BankAccount))
            {
                output.WriteLine($"Bank:       {draft.BankName ?? "-"} / {draft.BankAccount ?? "-"} ({draft.SwiftCode ?? "-"})");
            }
        }
    }

    private static void WriteCompanyEntityDetail(TextWriter output, CompanyEntityResponse response)
    {
        var e = response.Entity;
        output.WriteLine($"ID:            {CliParsingHelper.FmtInt(e.Id)}");
        output.WriteLine($"Name:          {e.CompanyName}");
        if (!string.IsNullOrWhiteSpace(e.CompanyNameEnglish))
        {
            output.WriteLine($"English Name:  {e.CompanyNameEnglish}");
        }

        output.WriteLine($"Entity Code:   {e.EntityCode}");
        output.WriteLine($"Base Currency: {e.BaseCurrency ?? "-"}");
        output.WriteLine($"Ledger:        {(e.CreateLedger ? "Enabled" : "Disabled")}");
        if (e.LockedBeforeDate.HasValue)
        {
            output.WriteLine($"Locked Before: {CliParsingHelper.FmtDate(e.LockedBeforeDate.Value)} UTC");
        }
        if (!string.IsNullOrWhiteSpace(e.LegalRepresentative))
        {
            output.WriteLine($"Legal Rep:     {e.LegalRepresentative}");
        }

        if (!string.IsNullOrWhiteSpace(e.RegisteredAddress))
        {
            output.WriteLine($"Registered:    {e.RegisteredAddress}");
        }

        if (!string.IsNullOrWhiteSpace(e.BankName) || !string.IsNullOrWhiteSpace(e.BankAccount))
        {
            output.WriteLine($"Bank:          {e.BankName ?? "-"} / {e.BankAccount ?? "-"}");
        }

        output.WriteLine(
            $"Relations:     Employees={CliParsingHelper.FmtInt(response.SignedEmployeesCount)}, IntangibleAssets={CliParsingHelper.FmtInt(response.IntangibleAssetsCount)}" +
            (response.ServersCount.HasValue ? $", Servers={CliParsingHelper.FmtInt(response.ServersCount.Value)}" : string.Empty));
    }
}
