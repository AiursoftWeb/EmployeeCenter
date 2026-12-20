using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.AiAssistantViewModels;

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "AI Assistant";
    }

    public bool Configured { get; set; }

    public Guid? InitialConversationId { get; set; }
}
