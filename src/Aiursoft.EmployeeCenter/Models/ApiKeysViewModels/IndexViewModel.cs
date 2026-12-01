using System.Diagnostics.CodeAnalysis;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ApiKeysViewModels;

[ExcludeFromCodeCoverage]
public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "API Keys";
    }

    public IReadOnlyList<PersonalApiKey> ApiKeys { get; init; } = [];
}
