using System.CommandLine;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class CertificateHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "certificate";
    protected override string Description => "Generate localized employment and income certificates.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new CulturesHandler(env),
        new GenerateHandler(env)
    ];

    private sealed class CulturesHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "cultures";
        protected override string Description => "List all supported certificate languages/cultures.";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListCertificateCulturesAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (CertificateCulturesResponse)result;
            output.WriteLine($"Supported Certificate Cultures ({CliParsingHelper.FmtInt(r.Cultures.Count)}):");
            foreach (var c in r.Cultures)
            {
                output.WriteLine($"  {c.Code,-8} {c.DisplayName}");
            }
        }
    }

    private sealed class GenerateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "generate";
        protected override string Description => "Generate an Employment or Income certificate.";

        private readonly Option<string> _type = new("--type") { Description = "Certificate type: Employment or Income.", DefaultValueFactory = _ => "Employment" };
        private readonly Option<string> _lang = new("--lang") { Description = "Language/culture code (default: zh-CN).", DefaultValueFactory = _ => "zh-CN" };
        private readonly Option<string?> _userId = new("--user-id") { Description = "Target user ID (omit for self; requires CanPrintCertificates for others)." };
        protected override IEnumerable<Option> CommandOptions() => [_type, _lang, _userId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GenerateCertificateAsync(new GenerateCertificateRequest
            {
                Type = context.GetValue(_type) ?? "Employment",
                Language = context.GetValue(_lang) ?? "zh-CN",
                UserId = context.GetValue(_userId)
            });

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var r = (CertificateResponse)result;
            output.WriteLine($"[{r.Type}] {r.Title} ({r.NormalizedLanguage}, {r.Direction})");
            output.WriteLine($"  Employee: {r.TargetUserDisplayName} ({r.TargetUserId})");
            output.WriteLine($"  Company: {r.DisplayedCompanyName} | Issue Date: {r.FormattedIssueDate}");
            output.WriteLine($"  P1: {r.Paragraph1Html}");
            output.WriteLine($"  P2: {r.Paragraph2Html}");
        }
    }
}
