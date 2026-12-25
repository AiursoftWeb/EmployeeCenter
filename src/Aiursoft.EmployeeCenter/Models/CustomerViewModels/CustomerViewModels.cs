using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.CustomerViewModels;

public class CustomerIndexViewModel : UiStackLayoutViewModel
{
    public CustomerIndexViewModel() => PageTitle = "Project Customers";

    public IReadOnlyList<Customer> Customers { get; init; } = [];
}

public class CustomerEditorViewModel : UiStackLayoutViewModel
{
    public CustomerEditorViewModel() => PageTitle = "Create Customer";

    [Required]
    [MaxLength(50)]
    [RegularExpression("^[A-Za-z0-9_-]+$")]
    [Display(Name = "Customer Code")]
    public string Code { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    [Display(Name = "Legal Name")]
    public string LegalName { get; set; } = string.Empty;

    [MaxLength(100)]
    [Display(Name = "Short Name")]
    public string? ShortName { get; set; }

    [MaxLength(50)]
    [Display(Name = "Tax Identifier")]
    public string? TaxIdentifier { get; set; }

    [MaxLength(500)]
    [Display(Name = "Registered Address")]
    public string? RegisteredAddress { get; set; }

    [Required]
    [MaxLength(10)]
    [Display(Name = "Base Currency")]
    public string BaseCurrency { get; set; } = "CNY";
}
