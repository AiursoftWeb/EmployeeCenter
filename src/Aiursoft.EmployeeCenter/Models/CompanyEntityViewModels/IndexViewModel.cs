using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.CompanyEntityViewModels;

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "Companies and Contacts";
    }

    public string Tab { get; set; } = "companies";
    public string Role { get; set; } = "all";
    public string? Keyword { get; set; }
    public int? CompanyEntityId { get; set; }
    public int Page { get; set; } = 1;
    public int TotalCount { get; set; }
    public int TotalPages => Math.Max(1, (TotalCount + 24) / 25);
    public IEnumerable<CustomerRelationship> Contacts { get; set; } = [];

    [Display(Name = "Entities")]
    public IEnumerable<CompanyEntity> Entities { get; set; } = new List<CompanyEntity>();
}
