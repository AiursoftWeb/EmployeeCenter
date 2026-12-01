using System.Diagnostics.CodeAnalysis;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ApiKeysViewModels;

[ExcludeFromCodeCoverage]
public class DeleteViewModel : UiStackLayoutViewModel
{
    public DeleteViewModel()
    {
        PageTitle = "Revoke API Key";
    }

    public required PersonalApiKey Key { get; init; }
}
