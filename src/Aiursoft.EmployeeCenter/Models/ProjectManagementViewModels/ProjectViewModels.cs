using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.UiStack.Layout;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Aiursoft.EmployeeCenter.Models.ProjectManagementViewModels;

public class ProjectIndexViewModel : UiStackLayoutViewModel
{
    public ProjectIndexViewModel() => PageTitle = "Business Projects";

    public IReadOnlyList<Project> Projects { get; init; } = [];
    public IReadOnlySet<int> EditableProjectIds { get; init; } = new HashSet<int>();
    public bool CanCreate { get; init; }
}

public class ProjectEditorViewModel : UiStackLayoutViewModel
{
    public ProjectEditorViewModel() => PageTitle = "Create Business Project";

    public int? Id { get; set; }
    public bool IsNew => !Id.HasValue;
    public long Version { get; set; }
    public int? SourceRequirementId { get; set; }
    [BindNever]
    public ProjectStatus Status { get; set; } = ProjectStatus.Draft;

    [BindNever]
    public bool CanEditStructuralFields { get; set; } = true;

    [BindNever]
    public bool CanEditInitialBudget { get; set; } = true;

    [Required]
    [MaxLength(200)]
    [Display(Name = "Project Name")]
    public string Name { get; set; } = string.Empty;

    [Required]
    [Display(Name = "Project Type")]
    public ProjectType Type { get; set; }

    [Required]
    [Range(1, int.MaxValue)]
    [Display(Name = "Customer")]
    public int CustomerId { get; set; }

    [Display(Name = "Owning Company Entity")]
    public int? OwningCompanyEntityId { get; set; }

    [Display(Name = "Project Manager")]
    public string? ManagerId { get; set; }

    [Required]
    [MaxLength(10)]
    [Display(Name = "Currency")]
    public string Currency { get; set; } = "CNY";

    [Range(typeof(decimal), "0", "999999999999999.9999", ParseLimitsInInvariantCulture = true)]
    [Display(Name = "Initial Budget")]
    public decimal BudgetAmount { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "Planned Start Date")]
    public DateTime? PlannedStartDate { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "Planned End Date")]
    public DateTime? PlannedEndDate { get; set; }

    [Display(Name = "Description")]
    public string? Description { get; set; }

    public IReadOnlyList<Customer> Customers { get; set; } = [];
    public IReadOnlyList<CompanyEntity> CompanyEntities { get; set; } = [];
    public IReadOnlyList<User> Users { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class ProjectDetailsViewModel : UiStackLayoutViewModel
{
    public ProjectDetailsViewModel() => PageTitle = "Project Details";

    public required Project Project { get; init; }
    public bool CanAdminister { get; init; }
    public bool CanManageNodes { get; init; }
    public bool CanEdit { get; init; }
    public bool CanEditDraft => CanEdit;
    public bool CanManageMembers { get; init; }
    public decimal AllocatedNodeWeight { get; init; }
    public decimal RemainingNodeWeight => Math.Max(0m, 100m - AllocatedNodeWeight);
    public decimal OverallocatedNodeWeight => Math.Max(0m, AllocatedNodeWeight - 100m);
    public IReadOnlyDictionary<int, ProjectNodePolicyResult> NodePolicies { get; init; } =
        new Dictionary<int, ProjectNodePolicyResult>();
    public IReadOnlyList<User> Users { get; init; } = [];
    public IReadOnlyList<ProjectStatus> AllowedStatusTransitions { get; init; } = [];
    public IReadOnlyList<ProjectMemberRole> AssignableMemberRoles { get; init; } = [];
}

public class ChangeProjectStatusViewModel
{
    [Required]
    public ProjectStatus Status { get; set; }

    [MaxLength(500)]
    public string? Reason { get; set; }
}

public class AddProjectMemberViewModel
{
    [Required]
    public string UserId { get; set; } = string.Empty;

    [Required]
    public ProjectMemberRole Role { get; set; } = ProjectMemberRole.Member;
}

public class AddProjectNodeViewModel
{
    [Required]
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(255)]
    public string? OwnerId { get; set; }

    [DataType(DataType.Date)]
    public DateTime? PlannedEndDate { get; set; }

    [Range(typeof(decimal), "0", "100", ParseLimitsInInvariantCulture = true)]
    [RegularExpression(@"^\d{1,3}([.,]\d{1,2})?$", ErrorMessage = "Weight can have at most two decimal places.")]
    public decimal ProgressWeight { get; set; }
}

public class EditProjectNodeViewModel : UiStackLayoutViewModel
{
    public EditProjectNodeViewModel() => PageTitle = "Edit Project Node";

    [Required]
    public int ProjectId { get; set; }

    [Required]
    public int NodeId { get; set; }

    public long Version { get; set; }

    public int Sequence { get; set; }

    [Required]
    [MaxLength(200)]
    [Display(Name = "Node Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(255)]
    [Display(Name = "Owner")]
    public string? OwnerId { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "Planned Due Date")]
    public DateTime? PlannedEndDate { get; set; }

    [Range(typeof(decimal), "0", "100", ParseLimitsInInvariantCulture = true)]
    [RegularExpression(@"^\d{1,3}([.,]\d{1,2})?$", ErrorMessage = "Weight can have at most two decimal places.")]
    [Display(Name = "Progress Weight")]
    public decimal ProgressWeight { get; set; }

    [MaxLength(500)]
    [Display(Name = "Change Reason")]
    public string? ChangeReason { get; set; }

    [BindNever]
    public ProjectNodeEditPolicy EditPolicy { get; set; } = ProjectNodeEditPolicy.FullEdit;

    [BindNever]
    public bool CanEditStructure { get; set; } = true;

    [BindNever]
    public bool IsReadOnly { get; set; }

    [BindNever]
    public string PolicyExplanation { get; set; } = string.Empty;

    [BindNever]
    public IReadOnlyList<User> Users { get; set; } = [];
}
