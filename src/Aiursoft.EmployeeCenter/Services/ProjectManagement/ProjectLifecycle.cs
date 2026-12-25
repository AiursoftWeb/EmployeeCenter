using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.ProjectManagement;

public static class ProjectLifecycle
{
    private static readonly IReadOnlyDictionary<ProjectStatus, IReadOnlySet<ProjectStatus>> AllowedTransitions =
        new Dictionary<ProjectStatus, IReadOnlySet<ProjectStatus>>
        {
            [ProjectStatus.Draft] = new HashSet<ProjectStatus>
            {
                ProjectStatus.Active,
                ProjectStatus.Cancelled
            },
            [ProjectStatus.Active] = new HashSet<ProjectStatus>
            {
                ProjectStatus.OnHold,
                ProjectStatus.Closing
            },
            [ProjectStatus.OnHold] = new HashSet<ProjectStatus>
            {
                ProjectStatus.Active,
                ProjectStatus.Closing
            },
            [ProjectStatus.Closing] = new HashSet<ProjectStatus>
            {
                ProjectStatus.Active,
                ProjectStatus.Closed
            },
            [ProjectStatus.Closed] = new HashSet<ProjectStatus>(),
            [ProjectStatus.Cancelled] = new HashSet<ProjectStatus>()
        };

    public static bool CanTransition(ProjectStatus current, ProjectStatus next) =>
        current != next && AllowedTransitions[current].Contains(next);

    public static IReadOnlyList<ProjectStatus> GetAllowedTransitions(ProjectStatus current) =>
        AllowedTransitions[current].OrderBy(status => status).ToList();

    public static IReadOnlyList<string> ValidateActivation(
        int customerId,
        int? owningCompanyEntityId,
        string? managerId)
    {
        var errors = new List<string>();

        if (customerId <= 0)
        {
            errors.Add("A customer is required before the project can be activated.");
        }

        if (owningCompanyEntityId is null or <= 0)
        {
            errors.Add("An owning company entity is required before the project can be activated.");
        }

        if (string.IsNullOrWhiteSpace(managerId))
        {
            errors.Add("A project manager is required before the project can be activated.");
        }

        return errors;
    }
}
