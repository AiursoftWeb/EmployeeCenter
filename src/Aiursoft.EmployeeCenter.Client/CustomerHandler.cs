using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class CustomerHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "customer";
    protected override string Description => "Manage CRM customer relationships.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List customer relationships.";

        private readonly Option<int?> _companyId = new("--company-id") { Description = "Filter by company entity ID." };
        private readonly Option<string?> _search = new("--search") { Description = "Search by name, email, phone, job title, or WeChat ID." };
        protected override IEnumerable<Option> CommandOptions() => [_companyId, _search];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListCustomersAsync(context.GetValue(_companyId), context.GetValue(_search));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (CustomerListResponse)result;
            output.WriteLine($"Customers ({CliParsingHelper.FmtInt(r.Customers.Count)}):");
            if (r.Customers.Count == 0)
            {
                output.WriteLine("  (none)");
                return;
            }

            foreach (var c in r.Customers)
            {
                output.WriteLine($"  #{CliParsingHelper.FmtInt(c.Id)} {c.Name} | {c.JobTitle ?? "-"} | {c.CompanyEntityName ?? "-"} | {c.Email ?? "-"} | {c.Phone ?? "-"}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get customer relationship details.";

        private readonly Option<int> _id = new("--id") { Description = "Customer ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetCustomerAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((CustomerDetailResponse)result).Customer);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Create a customer relationship (requires CanManageCustomerRelationships).";

        private readonly Option<string> _name = new("--name") { Description = "Customer contact name.", Required = true };
        private readonly Option<int?> _companyId = new("--company-id") { Description = "Company entity ID." };
        private readonly Option<string?> _jobTitle = new("--job-title") { Description = "Job title." };
        private readonly Option<string?> _email = new("--email") { Description = "Email address." };
        private readonly Option<string?> _phone = new("--phone") { Description = "Phone number." };
        private readonly Option<string?> _address = new("--address") { Description = "Address." };
        private readonly Option<string?> _wechat = new("--wechat") { Description = "WeChat ID." };
        private readonly Option<string?> _remark = new("--remark") { Description = "Markdown remark." };
        protected override IEnumerable<Option> CommandOptions() => [_name, _companyId, _jobTitle, _email, _phone, _address, _wechat, _remark];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateCustomerAsync(new SaveCustomerRequest
            {
                Name = context.GetValue(_name)!,
                CompanyEntityId = context.GetValue(_companyId),
                JobTitle = context.GetValue(_jobTitle),
                Email = context.GetValue(_email),
                Phone = context.GetValue(_phone),
                Address = context.GetValue(_address),
                WeChatId = context.GetValue(_wechat),
                Remark = context.GetValue(_remark)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((CustomerDetailResponse)result).Customer);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a customer relationship.";

        private readonly Option<int> _id = new("--id") { Description = "Customer ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Customer contact name." };
        private readonly Option<int?> _companyId = new("--company-id") { Description = "Company entity ID." };
        private readonly Option<bool> _clearCompany = new("--clear-company") { Description = "Unlink company entity." };
        private readonly Option<string?> _jobTitle = new("--job-title") { Description = "Job title." };
        private readonly Option<string?> _email = new("--email") { Description = "Email address." };
        private readonly Option<string?> _phone = new("--phone") { Description = "Phone number." };
        private readonly Option<string?> _address = new("--address") { Description = "Address." };
        private readonly Option<string?> _wechat = new("--wechat") { Description = "WeChat ID." };
        private readonly Option<string?> _remark = new("--remark") { Description = "Markdown remark." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _name, _companyId, _clearCompany, _jobTitle, _email, _phone, _address, _wechat, _remark];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetCustomerAsync(id)).Customer;
            return await client.UpdateCustomerAsync(id, new SaveCustomerRequest
            {
                Name = context.GetValue(_name) ?? existing.Name,
                CompanyEntityId = context.GetValue(_clearCompany) ? null : context.GetValue(_companyId) ?? existing.CompanyEntityId,
                JobTitle = context.GetValue(_jobTitle) ?? existing.JobTitle,
                Email = context.GetValue(_email) ?? existing.Email,
                Phone = context.GetValue(_phone) ?? existing.Phone,
                Address = context.GetValue(_address) ?? existing.Address,
                WeChatId = context.GetValue(_wechat) ?? existing.WeChatId,
                Remark = context.GetValue(_remark) ?? existing.Remark
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteDetail(output, ((CustomerDetailResponse)result).Customer);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a customer relationship.";

        private readonly Option<int> _id = new("--id") { Description = "Customer ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteCustomerAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Customer deleted.");
    }

    private static void WriteDetail(TextWriter output, CustomerDto c)
    {
        output.WriteLine($"Customer #{CliParsingHelper.FmtInt(c.Id)}: {c.Name}");
        output.WriteLine($"  Company: {c.CompanyEntityName ?? "-"} | Title: {c.JobTitle ?? "-"}");
        output.WriteLine($"  Email: {c.Email ?? "-"} | Phone: {c.Phone ?? "-"} | WeChat: {c.WeChatId ?? "-"}");
        if (!string.IsNullOrWhiteSpace(c.Address)) output.WriteLine($"  Address: {c.Address}");
        if (!string.IsNullOrWhiteSpace(c.Remark)) output.WriteLine($"  Remark: {c.Remark}");
    }
}
