using Aiursoft.EmployeeCenter.Services.ProjectManagement;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ProjectLifecycleTests
{
    [TestMethod]
    [DataRow(ProjectStatus.Draft, ProjectStatus.Active)]
    [DataRow(ProjectStatus.Draft, ProjectStatus.Cancelled)]
    [DataRow(ProjectStatus.Active, ProjectStatus.OnHold)]
    [DataRow(ProjectStatus.Active, ProjectStatus.Closing)]
    [DataRow(ProjectStatus.OnHold, ProjectStatus.Active)]
    [DataRow(ProjectStatus.OnHold, ProjectStatus.Closing)]
    [DataRow(ProjectStatus.Closing, ProjectStatus.Active)]
    [DataRow(ProjectStatus.Closing, ProjectStatus.Closed)]
    public void AllowsExpectedTransitions(ProjectStatus current, ProjectStatus next)
    {
        Assert.IsTrue(ProjectLifecycle.CanTransition(current, next));
    }

    [TestMethod]
    [DataRow(ProjectStatus.Draft, ProjectStatus.Closed)]
    [DataRow(ProjectStatus.Active, ProjectStatus.Cancelled)]
    [DataRow(ProjectStatus.Closed, ProjectStatus.Active)]
    [DataRow(ProjectStatus.Cancelled, ProjectStatus.Draft)]
    public void RejectsInvalidTransitions(ProjectStatus current, ProjectStatus next)
    {
        Assert.IsFalse(ProjectLifecycle.CanTransition(current, next));
    }

    [TestMethod]
    public void ExposesOnlyAllowedTransitionsForEachCurrentStatus()
    {
        CollectionAssert.AreEquivalent(
            new[] { ProjectStatus.Active, ProjectStatus.Cancelled },
            ProjectLifecycle.GetAllowedTransitions(ProjectStatus.Draft).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { ProjectStatus.OnHold, ProjectStatus.Closing },
            ProjectLifecycle.GetAllowedTransitions(ProjectStatus.Active).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { ProjectStatus.Active, ProjectStatus.Closing },
            ProjectLifecycle.GetAllowedTransitions(ProjectStatus.OnHold).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { ProjectStatus.Active, ProjectStatus.Closed },
            ProjectLifecycle.GetAllowedTransitions(ProjectStatus.Closing).ToArray());
        Assert.IsEmpty(ProjectLifecycle.GetAllowedTransitions(ProjectStatus.Closed));
        Assert.IsEmpty(ProjectLifecycle.GetAllowedTransitions(ProjectStatus.Cancelled));
    }

    [TestMethod]
    public void ActivationRequiresCustomerCompanyAndManager()
    {
        var errors = ProjectLifecycle.ValidateActivation(0, null, " ");

        Assert.HasCount(3, errors);
    }

    [TestMethod]
    public void CompleteActivationDataPassesValidation()
    {
        var errors = ProjectLifecycle.ValidateActivation(1, 2, "manager-id");

        Assert.IsEmpty(errors);
    }
}
