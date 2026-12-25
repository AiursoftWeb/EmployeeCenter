using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.PaymentViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class ProjectFinanceController(
    EmployeeCenterDbContext dbContext,
    UserManager<User> userManager,
    IAuthorizationService authorizationService,
    ProjectQueryService projectQueryService,
    ProjectFinanceService financeService,
    ProjectFinanceDashboardService dashboardService) : Controller
{
    [HttpGet, Authorize(Policy = AppPermissionNames.CanViewProjectFinancials)]
    [Aiursoft.UiStack.Navigation.RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Project Billing",
        CascadedLinksIcon = "file-text",
        CascadedLinksOrder = 3,
        LinkText = "Project Finance Dashboards",
        LinkOrder = 6)]
    [FinancePageTitle("Project Finance Dashboards")]
    public async Task<IActionResult> Portfolio()
    {
        var projects = await dbContext.Projects.AsNoTracking()
            .Include(item => item.Customer)
            .Where(item => item.Status != ProjectStatus.Cancelled)
            .OrderBy(item => item.Code)
            .ToListAsync();
        return this.StackView(new ProjectFinancePortfolioViewModel { Projects = projects });
    }

    [HttpGet]
    public async Task<IActionResult> Index(int id)
    {
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        var canViewAll = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewAllProjects)).Succeeded;
        var canManage = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageProjectBudgets)).Succeeded;
        var canViewFinancials = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewProjectFinancials)).Succeeded;
        if (!await projectQueryService.CanAccessAsync(id, user.Id, canViewAll || canManage || canViewFinancials)) return NotFound();
        var project = await dbContext.Projects.AsNoTracking().Include(item => item.Customer).SingleAsync(item => item.Id == id);
        var canViewDashboard = canViewFinancials || project.CreatedById == user.Id || project.ManagerId == user.Id;
        var dashboard = canViewDashboard ? await dashboardService.GetAsync(id) : null;
        (decimal Budget, decimal Committed, decimal Actual, decimal Available, bool Controlled) summary = dashboard == null
            ? await financeService.GetBudgetSummaryAsync(id)
            : (dashboard.Budget, dashboard.BudgetCommitted, dashboard.ActualCost, dashboard.BudgetAvailable, dashboard.BudgetControlled);
        return this.StackView(new ProjectFinanceViewModel
        {
            Project = project,
            Budgets = await dbContext.ProjectBudgets.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.VersionNumber).ToListAsync(),
            Costs = await dbContext.ProjectCosts.AsNoTracking().Include(item => item.CostObject).Where(item => item.ProjectId == id).OrderByDescending(item => item.CostDate).ToListAsync(),
            Budget = summary.Budget, Committed = summary.Committed, Actual = summary.Actual, Available = summary.Available,
            Controlled = summary.Controlled, CanManageBudget = canManage,
            CanViewDashboard = canViewDashboard,
            CanOpenContracts = project.CreatedById == user.Id || project.ManagerId == user.Id ||
                               (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageSalesContracts)).Succeeded,
            CanOpenReceipts = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewReceipts)).Succeeded,
            CanOpenPayables = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanViewPayables)).Succeeded,
            CanApprovePayments = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanApprovePayments)).Succeeded,
            CanExecutePayments = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanExecutePayments)).Succeeded,
            Dashboard = dashboard,
            PageTitle = project.Name + " - Finance"
        });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = AppPermissionNames.CanManageProjectBudgets)]
    public async Task<IActionResult> ActivateBudget(int id, BudgetEditorViewModel model)
    {
        if (!ModelState.IsValid) return BadRequest("Enter a valid budget.");
        var user = await userManager.GetUserAsync(User); if (user == null) return Unauthorized();
        try { await financeService.CreateAndActivateBudgetAsync(id, model.Amount, model.EffectiveFrom, model.Reason, user); return RedirectToAction(nameof(Index), new { id }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The project budget changed concurrently."); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException) { TempData["ProjectFinanceError"] = ex.Message; return RedirectToAction(nameof(Index), new { id }); }
    }
}
