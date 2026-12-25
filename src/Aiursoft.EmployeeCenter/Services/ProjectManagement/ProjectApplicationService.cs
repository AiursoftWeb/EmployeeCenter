using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.ProjectManagementViewModels;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.ProjectManagement;

public class ProjectApplicationService(
    EmployeeCenterDbContext dbContext,
    DocumentSequenceService documentSequenceService,
    ProjectQueryService projectQueryService,
    ProjectNodePolicyService projectNodePolicyService,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService) : IScopedDependency
{
    public async Task<Project> CreateDraftAsync(
        ProjectEditorViewModel model,
        User creator,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(model.Type))
        {
            throw new InvalidOperationException("Select a valid project type.");
        }

        Requirement? sourceRequirement = null;
        if (model.SourceRequirementId.HasValue)
        {
            sourceRequirement = await dbContext.Requirements
                .AsNoTracking()
                .SingleOrDefaultAsync(requirement => requirement.Id == model.SourceRequirementId, cancellationToken)
                ?? throw new InvalidOperationException("The source requirement does not exist.");
            if (sourceRequirement.Status != RequirementStatus.Approved)
            {
                throw new InvalidOperationException("Only approved requirements can create projects.");
            }
            if (sourceRequirement.ProjectId.HasValue)
            {
                throw new InvalidOperationException("The requirement is already linked to a project.");
            }
        }

        await ValidateCompanyRolesAsync(model.CustomerId, model.OwningCompanyEntityId, cancellationToken);

        if (!string.IsNullOrWhiteSpace(model.ManagerId) &&
            !await dbContext.Users.AnyAsync(user => user.Id == model.ManagerId, cancellationToken))
        {
            throw new InvalidOperationException("Select an existing project manager.");
        }

        if (model.PlannedStartDate.HasValue && model.PlannedEndDate < model.PlannedStartDate)
        {
            throw new InvalidOperationException("The planned end date cannot be earlier than the start date.");
        }

        var code = await documentSequenceService.NextProjectCodeAsync(cancellationToken);
        if (model.SourceRequirementId.HasValue)
        {
            sourceRequirement = await dbContext.Requirements
                .SingleAsync(requirement => requirement.Id == model.SourceRequirementId, cancellationToken);
            if (sourceRequirement.Status != RequirementStatus.Approved)
            {
                throw new InvalidOperationException("Only approved requirements can create projects.");
            }
            if (sourceRequirement.ProjectId.HasValue)
            {
                throw new InvalidOperationException("The requirement is already linked to a project.");
            }
        }

        var normalizedCurrency = await currencyService.NormalizeAndValidateAmountAsync(
            model.Currency, model.BudgetAmount, "Initial budget", allowZero: true, cancellationToken: cancellationToken);
        var project = new Project
        {
            Code = code,
            Name = model.Name.Trim(),
            Type = model.Type,
            Status = ProjectStatus.Draft,
            CustomerId = model.CustomerId,
            OwningCompanyEntityId = model.OwningCompanyEntityId,
            ManagerId = string.IsNullOrWhiteSpace(model.ManagerId) ? null : model.ManagerId,
            CreatedById = creator.Id,
            Currency = normalizedCurrency,
            BudgetAmount = model.BudgetAmount,
            PlannedStartDate = model.PlannedStartDate,
            PlannedEndDate = model.PlannedEndDate,
            Description = model.Description,
            CreationTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow
        };
        var costObject = new CostObject
        {
            Code = code,
            Name = project.Name,
            Kind = CostObjectKind.Project,
            CompanyEntityId = project.OwningCompanyEntityId,
            Currency = project.Currency,
            Project = project
        };
        project.CostObject = costObject;

        if (!string.IsNullOrWhiteSpace(project.ManagerId))
        {
            project.Members.Add(new ProjectMember
            {
                UserId = project.ManagerId,
                UserDisplayName = await dbContext.Users
                    .Where(user => user.Id == project.ManagerId)
                    .Select(user => user.DisplayName)
                    .SingleAsync(cancellationToken),
                Role = ProjectMemberRole.Manager
            });
        }

        project.StatusHistory.Add(new ProjectStatusHistory
        {
            FromStatus = null,
            ToStatus = ProjectStatus.Draft,
            ChangedById = creator.Id,
            ChangedByDisplayName = creator.DisplayName,
            Reason = sourceRequirement == null
                ? "Project draft created."
                : $"Project draft created from requirement {sourceRequirement.Id}."
        });

        if (sourceRequirement != null)
        {
            sourceRequirement.Project = project;
            sourceRequirement.ConvertedAt = DateTime.UtcNow;
            sourceRequirement.ConvertedById = creator.Id;
        }

        dbContext.Projects.Add(project);
        auditService.Append("Project", project.Code, "Created", creator, after: new
        {
            project.Code,
            project.Name,
            Type = project.Type.ToString(),
            Status = project.Status.ToString(),
            project.CustomerId,
            project.ManagerId,
            project.Currency,
            project.BudgetAmount,
            SourceRequirementId = sourceRequirement?.Id
        });
        outboxService.Enqueue("ProjectCreated", new
        {
            project.Code,
            project.Name,
            SourceRequirementId = sourceRequirement?.Id
        });
        if (sourceRequirement != null)
        {
            auditService.Append("Requirement", sourceRequirement.Id.ToString(), "LinkedToProject", creator, metadata: new
            {
                ProjectCode = project.Code
            });
            outboxService.Enqueue("RequirementLinkedToProject", new
            {
                RequirementId = sourceRequirement.Id,
                ProjectCode = project.Code
            });
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        return project;
    }

    public async Task UpdateAsync(
        ProjectEditorViewModel model,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (!model.Id.HasValue)
        {
            throw new InvalidOperationException("Project ID is required.");
        }

        var project = await dbContext.Projects
            .Include(item => item.CostObject)
            .Include(item => item.Members)
            .SingleOrDefaultAsync(item => item.Id == model.Id.Value, cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");
        if (project.Status is ProjectStatus.Closed or ProjectStatus.Cancelled)
        {
            throw new InvalidOperationException("Closed or cancelled projects cannot be edited.");
        }
        if (project.Version != model.Version)
        {
            throw new DbUpdateConcurrencyException("The project was changed by another user.");
        }
        if (!Enum.IsDefined(model.Type))
        {
            throw new InvalidOperationException("Select a valid project type.");
        }

        var normalizedCurrency = await currencyService.RequireActiveOrUnchangedAsync(model.Currency, project.Currency, cancellationToken);
        await currencyService.ValidateAmountScaleOrHistoricalAsync(normalizedCurrency, model.BudgetAmount, "Initial budget", allowZero: true, cancellationToken: cancellationToken);
        var managerId = string.IsNullOrWhiteSpace(model.ManagerId) ? null : model.ManagerId;
        var structuralFields = ChangedStructuralFields(project, model.CustomerId, model.OwningCompanyEntityId, normalizedCurrency);
        var lockedFields = new List<string>();
        if (project.Status != ProjectStatus.Draft)
        {
            if (project.Type != model.Type) lockedFields.Add("Project Type");
            if (project.BudgetAmount != model.BudgetAmount) lockedFields.Add("Initial Budget");
        }
        var hasDownstreamBusinessData = project.Status != ProjectStatus.Draft &&
            await projectQueryService.HasDownstreamBusinessDataAsync(project.Id, cancellationToken);
        if (hasDownstreamBusinessData)
        {
            lockedFields.AddRange(structuralFields);
        }
        if (lockedFields.Count > 0)
        {
            throw new InvalidOperationException(
                $"The following fields are locked for this {project.Status} project: {string.Join(", ", lockedFields.Distinct())}.");
        }

        if (project.Status == ProjectStatus.Draft || structuralFields.Count > 0)
        {
            await ValidateCompanyRolesAsync(model.CustomerId, model.OwningCompanyEntityId, cancellationToken);
        }
        if (project.Status != ProjectStatus.Draft && managerId == null)
        {
            throw new InvalidOperationException("A project manager is required for an active or closing project.");
        }
        if (managerId != null &&
            !await dbContext.Users.AnyAsync(user => user.Id == managerId, cancellationToken))
        {
            throw new InvalidOperationException("Select an existing project manager.");
        }
        if (model.PlannedStartDate.HasValue && model.PlannedEndDate < model.PlannedStartDate)
        {
            throw new InvalidOperationException("The planned end date cannot be earlier than the start date.");
        }

        var before = new
        {
            project.Name,
            Type = project.Type.ToString(),
            project.CustomerId,
            project.OwningCompanyEntityId,
            project.ManagerId,
            project.Currency,
            project.BudgetAmount,
            project.PlannedStartDate,
            project.PlannedEndDate,
            project.Description,
            Status = project.Status.ToString()
        };
        var changedFields = new List<string>();
        if (project.Name != model.Name.Trim()) changedFields.Add("Name");
        if (project.Status == ProjectStatus.Draft && project.Type != model.Type) changedFields.Add("Project Type");
        changedFields.AddRange(structuralFields);
        if (project.ManagerId != managerId) changedFields.Add("Manager");
        if (project.Status == ProjectStatus.Draft && project.BudgetAmount != model.BudgetAmount) changedFields.Add("Initial Budget");
        if (project.PlannedStartDate != model.PlannedStartDate) changedFields.Add("Planned Start Date");
        if (project.PlannedEndDate != model.PlannedEndDate) changedFields.Add("Planned End Date");
        if (project.Description != model.Description) changedFields.Add("Description");

        project.Name = model.Name.Trim();
        if (project.Status == ProjectStatus.Draft)
        {
            project.Type = model.Type;
            project.BudgetAmount = model.BudgetAmount;
        }
        project.CustomerId = model.CustomerId;
        project.OwningCompanyEntityId = model.OwningCompanyEntityId;
        project.ManagerId = managerId;
        project.Currency = normalizedCurrency;
        project.PlannedStartDate = model.PlannedStartDate;
        project.PlannedEndDate = model.PlannedEndDate;
        project.Description = model.Description;
        project.UpdateTime = DateTime.UtcNow;

        if (project.CostObject != null)
        {
            project.CostObject.Name = project.Name;
            project.CostObject.CompanyEntityId = project.OwningCompanyEntityId;
            project.CostObject.Currency = project.Currency;
            project.CostObject.UpdateTime = DateTime.UtcNow;
        }

        foreach (var managerMember in project.Members.Where(member =>
                     member.Role == ProjectMemberRole.Manager && member.UserId != project.ManagerId))
        {
            managerMember.IsActive = false;
            managerMember.LeftAt = DateTime.UtcNow;
            managerMember.Role = ProjectMemberRole.Member;
        }
        if (project.ManagerId != null)
        {
            var newManager = project.Members.SingleOrDefault(member => member.UserId == project.ManagerId);
            var displayName = await dbContext.Users.Where(user => user.Id == project.ManagerId)
                .Select(user => user.DisplayName)
                .SingleAsync(cancellationToken);
            if (newManager == null)
            {
                project.Members.Add(new ProjectMember
                {
                    UserId = project.ManagerId,
                    UserDisplayName = displayName,
                    Role = ProjectMemberRole.Manager
                });
            }
            else
            {
                newManager.UserDisplayName = displayName;
                newManager.Role = ProjectMemberRole.Manager;
                newManager.IsActive = true;
                newManager.LeftAt = null;
            }
        }

        auditService.Append("Project", project.Code, "ProjectUpdated", actor, before: before, after: new
        {
            project.Name,
            Type = project.Type.ToString(),
            project.CustomerId,
            project.OwningCompanyEntityId,
            project.ManagerId,
            project.Currency,
            project.BudgetAmount,
            project.PlannedStartDate,
            project.PlannedEndDate,
            project.Description,
            Status = project.Status.ToString()
        }, metadata: new
        {
            ChangedFields = changedFields,
            LockedFields = GetLockedFields(project.Status, hasDownstreamBusinessData),
            Status = project.Status.ToString()
        });
        outboxService.Enqueue("ProjectUpdated", new
        {
            project.Id,
            project.Code,
            Status = project.Status.ToString(),
            ChangedFields = changedFields,
            LockedFields = GetLockedFields(project.Status, hasDownstreamBusinessData)
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static List<string> ChangedStructuralFields(
        Project project,
        int customerId,
        int? owningCompanyEntityId,
        string currency)
    {
        var fields = new List<string>();
        if (project.CustomerId != customerId) fields.Add("Customer");
        if (project.OwningCompanyEntityId != owningCompanyEntityId) fields.Add("Owning Company");
        if (!string.Equals(project.Currency, currency, StringComparison.Ordinal)) fields.Add("Currency");
        return fields;
    }

    private static IReadOnlyList<string> GetLockedFields(ProjectStatus status, bool hasDownstreamBusinessData)
    {
        var fields = new List<string>();
        if (status != ProjectStatus.Draft)
        {
            fields.Add("Project Type");
            fields.Add("Initial Budget");
        }
        if (hasDownstreamBusinessData)
        {
            fields.Add("Customer");
            fields.Add("Owning Company");
            fields.Add("Currency");
        }
        return fields;
    }

    private async Task ValidateCompanyRolesAsync(
        int customerId,
        int? owningCompanyEntityId,
        CancellationToken cancellationToken)
    {
        if (!await dbContext.Customers.AnyAsync(customer =>
                customer.Id == customerId && customer.IsActive && customer.CompanyEntity != null &&
                customer.CompanyEntity.IsActive && customer.CompanyEntity.CanBeCustomer, cancellationToken))
        {
            throw new InvalidOperationException("Select an active company with the customer role.");
        }

        if (owningCompanyEntityId.HasValue &&
            !await dbContext.CompanyEntities.AnyAsync(entity => entity.Id == owningCompanyEntityId &&
                entity.IsActive && entity.CanOwnProjects, cancellationToken))
        {
            throw new InvalidOperationException("Select an active company with the owning company role.");
        }
    }

    public async Task<int> LinkApprovedRequirementAsync(
        int requirementId,
        int projectId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var requirement = await dbContext.Requirements.FindAsync([requirementId], cancellationToken)
            ?? throw new KeyNotFoundException("Requirement not found.");
        if (requirement.ProjectId.HasValue)
        {
            return requirement.ProjectId.Value;
        }
        if (requirement.Status != RequirementStatus.Approved)
        {
            throw new InvalidOperationException("Only approved requirements can be linked to projects.");
        }
        if (!await dbContext.Projects.AnyAsync(project => project.Id == projectId, cancellationToken))
        {
            throw new InvalidOperationException("Select an existing project.");
        }

        requirement.ProjectId = projectId;
        requirement.ConvertedAt = DateTime.UtcNow;
        requirement.ConvertedById = actor.Id;
        var projectCode = await dbContext.Projects.Where(project => project.Id == projectId)
            .Select(project => project.Code)
            .SingleAsync(cancellationToken);
        auditService.Append("Requirement", requirement.Id.ToString(), "LinkedToProject", actor, metadata: new
        {
            ProjectId = projectId,
            ProjectCode = projectCode
        });
        outboxService.Enqueue("RequirementLinkedToProject", new
        {
            RequirementId = requirement.Id,
            ProjectId = projectId,
            ProjectCode = projectCode
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return projectId;
    }

    public async Task ChangeStatusAsync(
        int projectId,
        ProjectStatus nextStatus,
        User actor,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        var project = await dbContext.Projects.FindAsync([projectId], cancellationToken);
        if (project == null)
        {
            throw new KeyNotFoundException("Project not found.");
        }

        if (!ProjectLifecycle.CanTransition(project.Status, nextStatus))
        {
            throw new InvalidOperationException($"Cannot change project status from {project.Status} to {nextStatus}.");
        }

        if (nextStatus == ProjectStatus.Active)
        {
            var errors = ProjectLifecycle.ValidateActivation(project.CustomerId, project.OwningCompanyEntityId, project.ManagerId);
            if (errors.Count > 0)
            {
                throw new InvalidOperationException(string.Join(" ", errors));
            }
            await ValidateCompanyRolesAsync(project.CustomerId, project.OwningCompanyEntityId, cancellationToken);
        }

        var previous = project.Status;
        project.Status = nextStatus;
        project.UpdateTime = DateTime.UtcNow;
        if (nextStatus == ProjectStatus.Closed)
        {
            project.ActualEndDate = DateTime.UtcNow;
        }

        dbContext.ProjectStatusHistories.Add(new ProjectStatusHistory
        {
            ProjectId = project.Id,
            FromStatus = previous,
            ToStatus = nextStatus,
            ChangedById = actor.Id,
            ChangedByDisplayName = actor.DisplayName,
            Reason = reason
        });
        auditService.Append("Project", project.Code, "StatusChanged", actor,
            before: new { Status = previous.ToString() },
            after: new { Status = nextStatus.ToString() },
            metadata: new { Reason = reason });
        outboxService.Enqueue("ProjectStatusChanged", new
        {
            project.Id,
            project.Code,
            From = previous.ToString(),
            To = nextStatus.ToString(),
            Reason = reason
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task AddMemberAsync(
        int projectId,
        User user,
        ProjectMemberRole role,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var project = await dbContext.Projects.FindAsync([projectId], cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");
        if (role == ProjectMemberRole.Manager)
        {
            throw new InvalidOperationException("Assign the project manager from the project draft editor.");
        }
        if (project.ManagerId == user.Id)
        {
            throw new InvalidOperationException("The current project manager role cannot be changed from member management.");
        }
        var existing = await dbContext.ProjectMembers
            .SingleOrDefaultAsync(member => member.ProjectId == projectId && member.UserId == user.Id, cancellationToken);

        if (existing != null)
        {
            existing.Role = role;
            existing.IsActive = true;
            existing.LeftAt = null;
            existing.UserDisplayName = user.DisplayName;
        }
        else
        {
            project.Members.Add(new ProjectMember
            {
                UserId = user.Id,
                UserDisplayName = user.DisplayName,
                Role = role
            });
        }
        auditService.Append("Project", project.Code, "MemberUpserted", actor, metadata: new
        {
            MemberUserId = user.Id,
            Role = role.ToString()
        });
        outboxService.Enqueue("ProjectMemberUpserted", new
        {
            project.Id,
            project.Code,
            MemberUserId = user.Id,
            Role = role.ToString()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task AddNodeAsync(
        int projectId,
        AddProjectNodeViewModel model,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var project = await EditableNodeProjectAsync(projectId, cancellationToken);
        await TouchProjectVersionAsync(project, cancellationToken);
        ValidateNodeInput(project, model.Name, model.OwnerId, model.PlannedEndDate, model.ProgressWeight);
        await ValidateNodeOwnerAsync(model.OwnerId, cancellationToken);

        var currentEffectiveWeight = await EffectiveNodeWeightAsync(projectId, cancellationToken: cancellationToken);
        var proposedEffectiveWeight = currentEffectiveWeight + model.ProgressWeight;
        if (proposedEffectiveWeight > 100m)
        {
            throw new InvalidOperationException(
                $"Effective project node weight cannot exceed 100.00%. Current allocation is {currentEffectiveWeight:N2}% and this node would make it {proposedEffectiveWeight:N2}%. Cancelled and skipped nodes do not count.");
        }

        var nextSequence = (await dbContext.ProjectNodes
            .Where(node => node.ProjectId == projectId)
            .MaxAsync(node => (int?)node.Sequence, cancellationToken) ?? 0) + 1;
        var node = new ProjectNode
        {
            ProjectId = project.Id,
            Sequence = nextSequence,
            Name = model.Name.Trim(),
            OwnerId = NormalizeOwnerId(model.OwnerId),
            PlannedEndDate = model.PlannedEndDate,
            ProgressWeight = model.ProgressWeight,
            Status = ProjectNodeStatus.NotStarted
        };
        dbContext.ProjectNodes.Add(node);
        await dbContext.SaveChangesAsync(cancellationToken);
        auditService.Append("ProjectNode", node.Id.ToString(), "NodeAdded", actor, after: new
        {
            ProjectId = project.Id,
            NodeId = node.Id,
            node.Sequence,
            node.Name,
            node.OwnerId,
            node.PlannedEndDate,
            node.ProgressWeight,
            Status = node.Status.ToString()
        });
        outboxService.Enqueue("ProjectNodeAdded", new
        {
            ProjectId = project.Id,
            NodeId = node.Id,
            project.Code,
            node.Sequence,
            node.Name,
            node.ProgressWeight
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task EditNodeAsync(
        EditProjectNodeViewModel model,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginNodeTransactionAsync(cancellationToken);
        var project = await projectNodePolicyService.LockProjectAsync(model.ProjectId, cancellationToken);
        var node = await dbContext.ProjectNodes.SingleOrDefaultAsync(item =>
                item.Id == model.NodeId && item.ProjectId == model.ProjectId, cancellationToken)
            ?? throw new KeyNotFoundException("Project node not found.");
        if (node.Version != model.Version)
        {
            throw new DbUpdateConcurrencyException("The project node was changed by another user.");
        }

        var policy = await projectNodePolicyService.GetForMutationAsync(project, node, cancellationToken);
        if (policy.IsReadOnly)
        {
            throw new InvalidOperationException(policy.Explanation);
        }

        var normalizedName = model.Name.Trim();
        var normalizedOwnerId = NormalizeOwnerId(model.OwnerId);
        var normalizedEndDate = model.PlannedEndDate?.Date;
        var changedFields = new List<string>();
        if (!string.Equals(node.Name, normalizedName, StringComparison.Ordinal)) changedFields.Add(nameof(node.Name));
        if (node.ProgressWeight != model.ProgressWeight) changedFields.Add(nameof(node.ProgressWeight));
        if (!string.Equals(node.OwnerId, normalizedOwnerId, StringComparison.Ordinal)) changedFields.Add(nameof(node.OwnerId));
        if (node.PlannedEndDate?.Date != normalizedEndDate) changedFields.Add(nameof(node.PlannedEndDate));

        if (!policy.CanEditStructure &&
            (!string.Equals(node.Name, normalizedName, StringComparison.Ordinal) ||
             node.ProgressWeight != model.ProgressWeight))
        {
            throw new InvalidOperationException(
                "Node Name and Progress Weight are locked by active contract or invoice activity.");
        }

        var operationalChange = !string.Equals(node.OwnerId, normalizedOwnerId, StringComparison.Ordinal) ||
                                node.PlannedEndDate?.Date != normalizedEndDate;
        var changeReason = string.IsNullOrWhiteSpace(model.ChangeReason) ? null : model.ChangeReason.Trim();
        if (policy.EditPolicy == ProjectNodeEditPolicy.OperationalOnly && operationalChange && changeReason == null)
        {
            throw new InvalidOperationException(
                "A nonblank change reason is required when changing the owner or planned due date.");
        }
        if (changeReason?.Length > 500)
        {
            throw new InvalidOperationException("Change reason cannot exceed 500 characters.");
        }

        ValidateNodeInput(project, normalizedName, normalizedOwnerId, normalizedEndDate, model.ProgressWeight);
        await ValidateNodeOwnerAsync(normalizedOwnerId, cancellationToken);
        if (changedFields.Count == 0)
        {
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return;
        }

        var currentEffectiveWeight = await EffectiveNodeWeightAsync(model.ProjectId, cancellationToken: cancellationToken);
        var proposedEffectiveWeight = IsEffectiveNode(node.Status)
            ? currentEffectiveWeight - node.ProgressWeight + model.ProgressWeight
            : currentEffectiveWeight;
        if (IsEffectiveNode(node.Status) && node.ProgressWeight != model.ProgressWeight &&
            proposedEffectiveWeight > 100m && proposedEffectiveWeight >= currentEffectiveWeight)
        {
            throw new InvalidOperationException(
                $"Effective project node weight cannot increase while the project is overallocated. Current allocation is {currentEffectiveWeight:N2}% and the proposed allocation is {proposedEffectiveWeight:N2}%. Reduce it toward 100.00%; cancelled and skipped nodes do not count.");
        }

        var before = NodeSnapshot(project.Id, node);
        await TouchProjectVersionAsync(project, cancellationToken);
        node.Name = normalizedName;
        node.OwnerId = normalizedOwnerId;
        node.PlannedEndDate = normalizedEndDate;
        node.ProgressWeight = model.ProgressWeight;
        node.UpdateTime = DateTime.UtcNow;
        var after = NodeSnapshot(project.Id, node);
        var action = policy.EditPolicy == ProjectNodeEditPolicy.OperationalOnly
            ? "NodeOperationalDetailsUpdated"
            : "NodeUpdated";
        var metadata = new
        {
            Policy = policy.EditPolicy.ToString(),
            ChangeReason = changeReason,
            ChangedFields = changedFields
        };
        auditService.Append("ProjectNode", node.Id.ToString(), action, actor,
            before: before, after: after, metadata: metadata);
        outboxService.Enqueue("ProjectNodeUpdated", new
        {
            ProjectId = project.Id,
            NodeId = node.Id,
            project.Code,
            node.Sequence,
            Action = action,
            Policy = policy.EditPolicy.ToString(),
            ChangeReason = changeReason,
            ChangedFields = changedFields,
            Before = before,
            After = after,
            BeforeEffectiveWeight = currentEffectiveWeight,
            AfterEffectiveWeight = proposedEffectiveWeight
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task DeleteNodeAsync(
        int projectId,
        int nodeId,
        long expectedVersion,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginNodeTransactionAsync(cancellationToken);
        var project = await projectNodePolicyService.LockProjectAsync(projectId, cancellationToken);
        var node = await dbContext.ProjectNodes.SingleOrDefaultAsync(item =>
                item.Id == nodeId && item.ProjectId == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Project node not found.");
        if (node.Version != expectedVersion)
        {
            throw new DbUpdateConcurrencyException("The project node was changed by another user.");
        }
        var policy = await projectNodePolicyService.GetForMutationAsync(project, node, cancellationToken);
        if (policy.IsReadOnly)
        {
            throw new InvalidOperationException(policy.Explanation);
        }
        if (!policy.CanDelete)
        {
            throw new InvalidOperationException(
                "This project node is referenced by an invoice plan and cannot be deleted. Financial and billing data is never cascaded.");
        }

        var before = NodeSnapshot(project.Id, node);
        await TouchProjectVersionAsync(project, cancellationToken);
        dbContext.ProjectNodes.Remove(node);
        auditService.Append("ProjectNode", node.Id.ToString(), "NodeDeleted", actor, before: before,
            metadata: new { ProjectId = project.Id, NodeId = node.Id, Policy = policy.EditPolicy.ToString() });
        outboxService.Enqueue("ProjectNodeDeleted", new
        {
            ProjectId = project.Id,
            NodeId = node.Id,
            project.Code,
            Policy = policy.EditPolicy.ToString(),
            Before = before
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task<Project> EditableNodeProjectAsync(int projectId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects.SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");
        if (project.Status is ProjectStatus.Closed or ProjectStatus.Cancelled)
        {
            throw new InvalidOperationException("Nodes on closed or cancelled projects cannot be changed.");
        }
        return project;
    }

    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginNodeTransactionAsync(
        CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational()) return null;
        return await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
    }

    private static object NodeSnapshot(int projectId, ProjectNode node) => new
    {
        ProjectId = projectId,
        NodeId = node.Id,
        node.Sequence,
        node.Name,
        node.OwnerId,
        node.PlannedEndDate,
        node.ProgressWeight,
        Status = node.Status.ToString(),
        node.CompletionPercentage,
        node.ActualStartDate,
        node.ActualEndDate,
        node.CompletionCondition
    };

    private static void ValidateNodeInput(
        Project project,
        string name,
        string? ownerId,
        DateTime? plannedEndDate,
        decimal progressWeight)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
        {
            throw new InvalidOperationException("Enter a node name of at most 200 characters.");
        }
        if (ownerId?.Length > 255)
        {
            throw new InvalidOperationException("Select a valid node owner.");
        }
        if (progressWeight is < 0m or > 100m || decimal.Round(progressWeight, 2) != progressWeight)
        {
            throw new InvalidOperationException("Node weight must be between 0.00% and 100.00% with at most two decimal places.");
        }
        if (plannedEndDate.HasValue && project.PlannedStartDate.HasValue &&
            plannedEndDate.Value.Date < project.PlannedStartDate.Value.Date)
        {
            throw new InvalidOperationException("The node due date cannot be earlier than the project planned start date.");
        }
        if (plannedEndDate.HasValue && project.PlannedEndDate.HasValue &&
            plannedEndDate.Value.Date > project.PlannedEndDate.Value.Date)
        {
            throw new InvalidOperationException("The node due date cannot be later than the project planned end date.");
        }
    }

    private async Task ValidateNodeOwnerAsync(string? ownerId, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(ownerId) &&
            !await dbContext.Users.AnyAsync(user => user.Id == ownerId, cancellationToken))
        {
            throw new InvalidOperationException("Select an existing node owner.");
        }
    }

    private Task<decimal> EffectiveNodeWeightAsync(
        int projectId,
        CancellationToken cancellationToken = default) =>
        dbContext.ProjectNodes
            .Where(node => node.ProjectId == projectId &&
                           node.Status != ProjectNodeStatus.Cancelled &&
                           node.Status != ProjectNodeStatus.Skipped)
            .SumAsync(node => node.ProgressWeight, cancellationToken);

    private async Task TouchProjectVersionAsync(Project project, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            project.Version++;
            return;
        }

        var expected = project.Version;
        var updated = await dbContext.Projects
            .Where(item => item.Id == project.Id && item.Version == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1), cancellationToken);
        if (updated != 1)
        {
            throw new DbUpdateConcurrencyException("The project node collection changed concurrently.");
        }
        var property = dbContext.Entry(project).Property(item => item.Version);
        property.CurrentValue = expected + 1;
        property.OriginalValue = expected + 1;
        property.IsModified = false;
    }

    private static bool IsEffectiveNode(ProjectNodeStatus status) =>
        status is not ProjectNodeStatus.Cancelled and not ProjectNodeStatus.Skipped;

    private static string? NormalizeOwnerId(string? ownerId) =>
        string.IsNullOrWhiteSpace(ownerId) ? null : ownerId;

}
