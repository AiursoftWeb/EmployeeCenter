using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Agent.Tools;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Agent;

/// <summary>
/// First line of defense: dynamically constructs the read-only tool catalog for each request
/// based solely on the authenticated actor's verified <see cref="AppPermissionNames"/> claims
/// and row-level ownership/share grants. Unauthorized tools are never exposed in the tool schema.
/// </summary>
public sealed class EmployeeCenterAgentToolCatalog(
    EmployeeCenterDbContext dbContext,
    GlobalSettingsService globalSettingsService,
    LeaveBalanceService leaveBalanceService,
    LedgerBalanceService ledgerBalanceService)
{
    public async Task<IReadOnlyList<IAgentTool>> BuildToolsAsync(
        EmployeeCenterAgentActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (!actor.HasPermission(AppPermissionNames.CanChatWithAi))
        {
            return [];
        }

        var tools = new List<IAgentTool>
        {
            // A. Personal self-service tools (hard-scoped to actor.UserId)
            new GetMyProfileAgentTool(actor, dbContext),
            new GetMyLeaveStatusAgentTool(actor, dbContext, leaveBalanceService),
            new GetMyPayrollsAgentTool(actor, dbContext),
            new GetMyReimbursementsAgentTool(actor, dbContext),
            new GetMyWeeklyReportsAgentTool(actor, dbContext),
            new GetMyOnboardingTasksAgentTool(actor, dbContext),
            new GetMyAssetsAgentTool(actor, dbContext),

            // B. Public company information tools
            new SearchCompanyPoliciesAgentTool(actor, dbContext, globalSettingsService),
            new SearchBlueprintsAgentTool(actor, dbContext),
            new ReadBlueprintAgentTool(actor, dbContext),
            new SearchQualificationsAgentTool(actor, dbContext)
        };

        // C. Permission-gated management module tools
        if (actor.HasPermission(AppPermissionNames.CanManageLedger))
        {
            tools.Add(new ListFinanceAccountsAgentTool(actor, dbContext, ledgerBalanceService));
            tools.Add(new SearchTransactionsAgentTool(actor, dbContext));
            tools.Add(new GetTransactionDetailAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanViewContractHistory))
        {
            tools.Add(new SearchContractsAgentTool(actor, dbContext));
            tools.Add(new ReadContractOcrAgentTool(actor, dbContext));
        }

        var canAccessAnyAudio = actor.HasPermission(AppPermissionNames.CanManageAudio);
        if (!canAccessAnyAudio)
        {
            var userId = actor.UserId;
            var roleIds = actor.RoleIds;
            canAccessAnyAudio = await dbContext.Audios
                .AsNoTracking()
                .AnyAsync(a =>
                    a.OwnerId == userId ||
                    a.AudioShares.Any(s =>
                        s.SharedWithUserId == userId ||
                        (s.SharedWithRoleId != null && roleIds.Contains(s.SharedWithRoleId))),
                    cancellationToken);
        }

        if (canAccessAnyAudio)
        {
            tools.Add(new SearchMeetingTranscriptsAgentTool(actor, dbContext));
            tools.Add(new ReadMeetingMinutesAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanManageAnyoneWeeklyReport))
        {
            tools.Add(new SearchTeamWeeklyReportsAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanApproveAnyLeave))
        {
            tools.Add(new SearchLeaveApplicationsAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanApproveReimbursement))
        {
            tools.Add(new SearchReimbursementsAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanManagePayroll))
        {
            tools.Add(new QueryPayrollSummaryAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanManageAssets))
        {
            tools.Add(new SearchAssetsAgentTool(actor, dbContext));
            tools.Add(new SearchIntangibleAssetsAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanViewInfrastructure))
        {
            tools.Add(new SearchServersAgentTool(actor, dbContext));
            tools.Add(new SearchServicesAgentTool(actor, dbContext));
            tools.Add(new GetServiceAuditIssuesAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanManageCustomerRelationships))
        {
            tools.Add(new SearchCustomersAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanManageMarketChannels))
        {
            tools.Add(new SearchMarketChannelsAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanManageCompanyEntities))
        {
            tools.Add(new ListCompanyEntitiesAgentTool(actor, dbContext));
        }

        if (actor.HasPermission(AppPermissionNames.CanReadUsers))
        {
            tools.Add(new SearchEmployeesAgentTool(actor, dbContext));
        }

        if (actor.HasAnyPermission(AppPermissionNames.CanViewReportLine, AppPermissionNames.CanReadUsers))
        {
            tools.Add(new GetOrgChartAgentTool(actor, dbContext));
        }

        return tools;
    }
}
