using System.Diagnostics.CodeAnalysis;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ApiKeysViewModels;

[ExcludeFromCodeCoverage]
public class UsageViewModel : UiStackLayoutViewModel
{
    public UsageViewModel()
    {
        PageTitle = "API Key Usage";
    }

    public required PersonalApiKey Key { get; init; }
    public string? RawKey { get; init; }
    public required string BaseUrl { get; init; }
}
