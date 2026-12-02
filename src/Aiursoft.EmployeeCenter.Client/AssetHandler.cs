using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class AssetHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "asset";
    protected override string Description => "Manage physical assets, assignments, self-service receipts, and asset catalog.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new MineHandler(env),
        new MyGetHandler(env),
        new ConfirmHandler(env),
        new RejectHandler(env),
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new AssignHandler(env),
        new ReturnHandler(env),
        new CategoryHandler(env),
        new ModelHandler(env),
        new LocationHandler(env),
        new VendorHandler(env)
    ];

    private sealed class MineHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "mine";
        protected override string Description => "List physical assets assigned to the current user.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListMyAssetsAsync();

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetList(output, ((AssetListResponse)result).Assets);
    }

    private sealed class MyGetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "my-get";
        protected override string Description => "Get details of an asset assigned to the current user.";

        private readonly Option<Guid> _id = new("--id") { Description = "Asset ID (GUID).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetMyAssetAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class ConfirmHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "confirm";
        protected override string Description => "Confirm receipt of a PendingAccept asset assigned to you.";

        private readonly Option<Guid> _id = new("--id") { Description = "Asset ID (GUID).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ConfirmMyAssetAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class RejectHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "reject";
        protected override string Description => "Reject receipt of a PendingAccept asset assigned to you.";

        private readonly Option<Guid> _id = new("--id") { Description = "Asset ID (GUID).", Required = true };
        private readonly Option<string> _reason = new("--reason") { Description = "Reason for rejecting receipt.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id, _reason];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.RejectMyAssetAsync(context.GetValue(_id), context.GetValue(_reason)!);

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List all physical assets (requires CanManageAssets).";

        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Filter by company entity ID." };
        private readonly Option<string?> _status = new("--status") { Description = "Filter by status (Idle, PendingAccept, InUse, Maintenance, Retired, Lost)." };
        private readonly Option<string?> _assigneeId = new("--assignee-id") { Description = "Filter by assignee user ID." };
        private readonly Option<int?> _locationId = new("--location-id") { Description = "Filter by location ID." };
        private readonly Option<string?> _search = new("--search") { Description = "Search by asset tag, serial number, brand, or model." };

        protected override IEnumerable<Option> CommandOptions() => [_companyEntityId, _status, _assigneeId, _locationId, _search];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListAssetsAsync(
                context.GetValue(_companyEntityId),
                context.GetValue(_status),
                context.GetValue(_assigneeId),
                context.GetValue(_locationId),
                context.GetValue(_search));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetList(output, ((AssetListResponse)result).Assets);
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details and history of a physical asset (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Asset ID (GUID).", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetAssetAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a physical asset (requires CanManageAssets).";

        private readonly Option<string> _tag = new("--tag") { Description = "Unique asset tag.", Required = true };
        private readonly Option<int> _modelId = new("--model-id") { Description = "Asset model ID.", Required = true };
        private readonly Option<string?> _serial = new("--serial") { Description = "Serial number." };
        private readonly Option<string> _status = new("--status") { Description = "Initial status (default: Idle).", DefaultValueFactory = _ => "Idle" };
        private readonly Option<string?> _assigneeId = new("--assignee-id") { Description = "Initial assignee user ID." };
        private readonly Option<int?> _locationId = new("--location-id") { Description = "Location ID." };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Company entity ID." };
        private readonly Option<string?> _purchaseDate = new("--purchase-date") { Description = "Purchase date (ISO 8601)." };
        private readonly Option<decimal?> _purchasePrice = new("--purchase-price") { Description = "Purchase price." };
        private readonly Option<int?> _vendorId = new("--vendor-id") { Description = "Vendor ID." };
        private readonly Option<string?> _warrantyExpireDate = new("--warranty-expire-date") { Description = "Warranty expiry date (ISO 8601)." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload to asset-invoices vault." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Already uploaded vault invoice path." };
        private readonly Option<bool> _reimbursed = new("--reimbursed") { Description = "Mark asset as reimbursed." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _tag, _modelId, _serial, _status, _assigneeId, _locationId, _companyEntityId,
            _purchaseDate, _purchasePrice, _vendorId, _warrantyExpireDate, _invoiceFile, _invoicePath, _reimbursed
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var invoiceUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client,
                "asset-invoice",
                context.GetValue(_invoiceFile),
                context.GetValue(_invoicePath));

            return await client.CreateAssetAsync(new CreateAssetRequest
            {
                AssetTag = context.GetValue(_tag)!,
                ModelId = context.GetValue(_modelId),
                SerialNumber = context.GetValue(_serial),
                Status = context.GetValue(_status) ?? "Idle",
                AssigneeId = context.GetValue(_assigneeId),
                LocationId = context.GetValue(_locationId),
                CompanyEntityId = context.GetValue(_companyEntityId),
                PurchaseDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_purchaseDate), "--purchase-date"),
                PurchasePrice = context.GetValue(_purchasePrice),
                VendorId = context.GetValue(_vendorId),
                WarrantyExpireDate = CliParsingHelper.ParseOptionalUtcDateTime(context.GetValue(_warrantyExpireDate), "--warranty-expire-date"),
                InvoiceFileUrl = invoiceUrl,
                IsReimbursed = context.GetValue(_reimbursed)
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a physical asset (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Asset ID (GUID).", Required = true };
        private readonly Option<string?> _tag = new("--tag") { Description = "Asset tag." };
        private readonly Option<int?> _modelId = new("--model-id") { Description = "Asset model ID." };
        private readonly Option<string?> _serial = new("--serial") { Description = "Serial number." };
        private readonly Option<string?> _status = new("--status") { Description = "Status." };
        private readonly Option<string?> _assigneeId = new("--assignee-id") { Description = "Assignee user ID." };
        private readonly Option<bool> _clearAssignee = new("--clear-assignee") { Description = "Clear assignee." };
        private readonly Option<int?> _locationId = new("--location-id") { Description = "Location ID." };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Company entity ID." };
        private readonly Option<string?> _purchaseDate = new("--purchase-date") { Description = "Purchase date (ISO 8601)." };
        private readonly Option<decimal?> _purchasePrice = new("--purchase-price") { Description = "Purchase price." };
        private readonly Option<int?> _vendorId = new("--vendor-id") { Description = "Vendor ID." };
        private readonly Option<string?> _warrantyExpireDate = new("--warranty-expire-date") { Description = "Warranty expiry date (ISO 8601)." };
        private readonly Option<string?> _invoiceFile = new("--invoice-file") { Description = "Local invoice file to upload." };
        private readonly Option<string?> _invoicePath = new("--invoice-path") { Description = "Remote invoice path." };
        private readonly Option<bool> _clearInvoice = new("--clear-invoice") { Description = "Clear invoice path." };
        private readonly Option<bool?> _reimbursed = new("--reimbursed") { Description = "Set reimbursed flag (true/false)." };
        private readonly Option<string?> _reason = new("--reason") { Description = "Audit reason for this update." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _tag, _modelId, _serial, _status, _assigneeId, _clearAssignee, _locationId, _companyEntityId,
            _purchaseDate, _purchasePrice, _vendorId, _warrantyExpireDate, _invoiceFile, _invoicePath, _clearInvoice,
            _reimbursed, _reason
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetAssetAsync(id)).Asset;

            var invoiceUrl = await CliParsingHelper.ResolveUploadedPathAsync(
                client,
                "asset-invoice",
                context.GetValue(_invoiceFile),
                context.GetValue(_invoicePath),
                existing.InvoiceFileUrl,
                context.GetValue(_clearInvoice));

            var assigneeId = context.GetValue(_clearAssignee)
                ? null
                : context.GetValue(_assigneeId) ?? existing.AssigneeId;

            return await client.UpdateAssetAsync(id, new UpdateAssetRequest
            {
                AssetTag = context.GetValue(_tag) ?? existing.AssetTag,
                ModelId = context.GetValue(_modelId) ?? existing.ModelId,
                SerialNumber = context.GetValue(_serial) ?? existing.SerialNumber,
                Status = context.GetValue(_status) ?? existing.Status,
                AssigneeId = assigneeId,
                LocationId = context.GetValue(_locationId) ?? existing.LocationId,
                CompanyEntityId = context.GetValue(_companyEntityId) ?? existing.CompanyEntityId,
                PurchaseDate = context.GetValue(_purchaseDate) != null
                    ? CliParsingHelper.ParseUtcDateTime(context.GetValue(_purchaseDate)!, "--purchase-date")
                    : existing.PurchaseDate,
                PurchasePrice = context.GetValue(_purchasePrice) ?? existing.PurchasePrice,
                VendorId = context.GetValue(_vendorId) ?? existing.VendorId,
                WarrantyExpireDate = context.GetValue(_warrantyExpireDate) != null
                    ? CliParsingHelper.ParseUtcDateTime(context.GetValue(_warrantyExpireDate)!, "--warranty-expire-date")
                    : existing.WarrantyExpireDate,
                InvoiceFileUrl = invoiceUrl,
                IsReimbursed = context.GetValue(_reimbursed) ?? (existing.IsReimbursed ?? false),
                Reason = context.GetValue(_reason)
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class AssignHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "assign";
        protected override string Description => "Assign an Idle asset to a user (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Asset ID (GUID).", Required = true };
        private readonly Option<string> _assigneeId = new("--assignee-id") { Description = "Target user ID.", Required = true };
        private readonly Option<string?> _notes = new("--notes") { Description = "Assignment notes." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _assigneeId, _notes];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.AssignAssetAsync(context.GetValue(_id), new AssignAssetRequest
            {
                AssigneeId = context.GetValue(_assigneeId)!,
                Notes = context.GetValue(_notes)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class ReturnHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "return";
        protected override string Description => "Return an InUse or PendingAccept asset to Idle (requires CanManageAssets).";

        private readonly Option<Guid> _id = new("--id") { Description = "Asset ID (GUID).", Required = true };
        private readonly Option<int?> _locationId = new("--location-id") { Description = "Optional new storage location ID." };
        private readonly Option<string?> _reason = new("--reason") { Description = "Return reason." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _locationId, _reason];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ReturnAssetAsync(context.GetValue(_id), new ReturnAssetRequest
            {
                LocationId = context.GetValue(_locationId),
                Reason = context.GetValue(_reason)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAssetDetail(output, (AssetDetailResponse)result);
    }

    private sealed class CategoryHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "category";
        protected override string Description => "Manage asset categories (requires CanManageAssets).";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListCategoriesHandler(env),
            new CreateCategoryHandler(env),
            new DeleteCategoryHandler(env)
        ];

        private sealed class ListCategoriesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List asset categories.";

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListAssetCategoriesAsync();

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (AssetCategoryListResponse)result;
                if (response.Categories.Count == 0)
                {
                    output.WriteLine("No asset categories found.");
                    return;
                }

                foreach (var c in response.Categories)
                {
                    output.WriteLine($"#{CliParsingHelper.FmtInt(c.Id)}  [{c.Code}] {c.Name} (Models: {CliParsingHelper.FmtInt(c.ModelCount)})");
                }
            }
        }

        private sealed class CreateCategoryHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create an asset category.";

            private readonly Option<string> _name = new("--name") { Description = "Category name.", Required = true };
            private readonly Option<string> _code = new("--code") { Description = "Short category code.", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_name, _code];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateAssetCategoryAsync(new CreateAssetCategoryRequest
                {
                    Name = context.GetValue(_name)!,
                    Code = context.GetValue(_code)!
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var c = ((AssetCategoryResponse)result).Category;
                output.WriteLine($"Created asset category #{CliParsingHelper.FmtInt(c.Id)} [{c.Code}] {c.Name}");
            }
        }

        private sealed class DeleteCategoryHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "delete";
            protected override string Description => "Delete an unused asset category.";

            private readonly Option<int> _id = new("--id") { Description = "Category ID.", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_id];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.DeleteAssetCategoryAsync(context.GetValue(_id));

            protected override void WriteHumanOutput(TextWriter output, object result) =>
                output.WriteLine(((AiurResponse)result).Message ?? "Asset category deleted.");
        }
    }

    private sealed class ModelHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "model";
        protected override string Description => "Manage asset models (requires CanManageAssets).";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListModelsHandler(env),
            new CreateModelHandler(env)
        ];

        private sealed class ListModelsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List asset models.";

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListAssetModelsAsync();

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (AssetModelListResponse)result;
                if (response.Models.Count == 0)
                {
                    output.WriteLine("No asset models found.");
                    return;
                }

                foreach (var m in response.Models)
                {
                    output.WriteLine($"#{CliParsingHelper.FmtInt(m.Id)}  {m.Brand} {m.ModelName} | Category: {m.CategoryName}");
                }
            }
        }

        private sealed class CreateModelHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create an asset model.";

            private readonly Option<int> _categoryId = new("--category-id") { Description = "Category ID.", Required = true };
            private readonly Option<string> _brand = new("--brand") { Description = "Brand name.", Required = true };
            private readonly Option<string> _modelName = new("--model-name") { Description = "Model name.", Required = true };
            private readonly Option<string?> _specs = new("--specs") { Description = "Technical specifications." };
            protected override IEnumerable<Option> CommandOptions() => [_categoryId, _brand, _modelName, _specs];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateAssetModelAsync(new CreateAssetModelRequest
                {
                    CategoryId = context.GetValue(_categoryId),
                    Brand = context.GetValue(_brand)!,
                    ModelName = context.GetValue(_modelName)!,
                    Specs = context.GetValue(_specs)
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var m = ((AssetModelResponse)result).Model;
                output.WriteLine($"Created asset model #{CliParsingHelper.FmtInt(m.Id)}: {m.Brand} {m.ModelName} ({m.CategoryName})");
            }
        }
    }

    private sealed class LocationHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "location";
        protected override string Description => "Manage asset and server locations (requires CanManageAssets).";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListLocationsHandler(env),
            new CreateLocationHandler(env)
        ];

        private sealed class ListLocationsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List locations.";

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListLocationsAsync();

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (LocationListResponse)result;
                if (response.Locations.Count == 0)
                {
                    output.WriteLine("No locations found.");
                    return;
                }

                foreach (var l in response.Locations)
                {
                    output.WriteLine($"#{CliParsingHelper.FmtInt(l.Id)}  {l.Name}");
                }
            }
        }

        private sealed class CreateLocationHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create a location.";

            private readonly Option<string> _name = new("--name") { Description = "Location name.", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_name];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateLocationAsync(new CreateLocationRequest { Name = context.GetValue(_name)! });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var l = ((LocationResponse)result).Location;
                output.WriteLine($"Created location #{CliParsingHelper.FmtInt(l.Id)}: {l.Name}");
            }
        }
    }

    private sealed class VendorHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "vendor";
        protected override string Description => "Manage asset vendors (requires CanManageAssets).";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListVendorsHandler(env),
            new CreateVendorHandler(env)
        ];

        private sealed class ListVendorsHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List vendors.";

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListVendorsAsync();

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (VendorListResponse)result;
                if (response.Vendors.Count == 0)
                {
                    output.WriteLine("No vendors found.");
                    return;
                }

                foreach (var v in response.Vendors)
                {
                    output.WriteLine($"#{CliParsingHelper.FmtInt(v.Id)}  {v.Name}{(string.IsNullOrWhiteSpace(v.ContactInfo) ? string.Empty : $" | {v.ContactInfo}")}");
                }
            }
        }

        private sealed class CreateVendorHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create a vendor.";

            private readonly Option<string> _name = new("--name") { Description = "Vendor name.", Required = true };
            private readonly Option<string?> _contact = new("--contact") { Description = "Vendor contact info." };
            protected override IEnumerable<Option> CommandOptions() => [_name, _contact];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateVendorAsync(new CreateVendorRequest
                {
                    Name = context.GetValue(_name)!,
                    ContactInfo = context.GetValue(_contact)
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var v = ((VendorResponse)result).Vendor;
                output.WriteLine($"Created vendor #{CliParsingHelper.FmtInt(v.Id)}: {v.Name}");
            }
        }
    }

    private static void WriteAssetList(TextWriter output, List<AssetDto> assets)
    {
        if (assets.Count == 0)
        {
            output.WriteLine("No assets found.");
            return;
        }

        foreach (var a in assets)
        {
            output.WriteLine(
                $"{a.Id}  [{a.Status}] {a.AssetTag} | {a.Brand} {a.ModelName} | Assignee: {a.AssigneeDisplayName ?? "-"} | Location: {a.LocationName ?? "-"}");
        }
    }

    private static void WriteAssetDetail(TextWriter output, AssetDetailResponse response)
    {
        var a = response.Asset;
        output.WriteLine($"Asset: {a.AssetTag} ({a.Id})");
        output.WriteLine($"Status: {a.Status}");
        output.WriteLine($"Model: {a.Brand} {a.ModelName} ({a.CategoryName}) [ModelId={CliParsingHelper.FmtInt(a.ModelId)}]");
        if (!string.IsNullOrWhiteSpace(a.SerialNumber)) output.WriteLine($"Serial: {a.SerialNumber}");
        output.WriteLine($"Assignee: {a.AssigneeDisplayName ?? "-"} ({a.AssigneeId ?? "-"})");
        output.WriteLine($"Location: {a.LocationName ?? "-"}");
        if (!string.IsNullOrWhiteSpace(a.CompanyEntityName)) output.WriteLine($"Company: {a.CompanyEntityName}");
        if (a.PurchasePrice.HasValue) output.WriteLine($"Purchase Price: {CliParsingHelper.FmtDecimal(a.PurchasePrice.Value)}");
        if (a.PurchaseDate.HasValue) output.WriteLine($"Purchase Date: {CliParsingHelper.FmtDate(a.PurchaseDate.Value)}");
        if (!string.IsNullOrWhiteSpace(a.VendorName)) output.WriteLine($"Vendor: {a.VendorName}");
        if (!string.IsNullOrWhiteSpace(a.InvoiceDownloadUrl)) output.WriteLine($"Invoice URL: {a.InvoiceDownloadUrl}");
        if (response.Histories.Count > 0)
        {
            output.WriteLine($"History ({CliParsingHelper.FmtInt(response.Histories.Count)}):");
            foreach (var h in response.Histories)
            {
                output.WriteLine(
                    $"  - {CliParsingHelper.FmtDateTime(h.Timestamp)} [{h.ActionType}] {h.FieldName ?? "-"}: {h.OldValue ?? "-"} -> {h.NewValue ?? "-"} ({h.Reason ?? "-"})");
            }
        }
    }
}
