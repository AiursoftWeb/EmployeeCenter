using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Payments;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public class ExpenseClaimService(
    EmployeeCenterDbContext dbContext,
    DocumentSequenceService documentSequenceService,
    AuditService auditService,
    OutboxService outboxService,
    ProjectFinanceService projectFinanceService,
    PaymentService paymentService,
    ExpenseEvidenceCleanupService evidenceCleanupService,
    CurrencyService currencyService,
    ExchangeRateService exchangeRateService,
    CityCatalogService cityCatalogService) : IScopedDependency
{
    public async Task<ExpenseClaim> CreateDraftAsync(
        string title,
        string? purpose,
        string currency,
        int? companyEntityId,
        User submitter,
        CancellationToken cancellationToken = default)
    {
        if (companyEntityId.HasValue &&
            !await dbContext.CompanyEntities.AnyAsync(entity => entity.Id == companyEntityId &&
                entity.IsActive && entity.CanOwnProjects, cancellationToken))
        {
            throw new InvalidOperationException("Select an active company with the owning company role.");
        }
        var normalizedCurrency = await currencyService.RequireActiveAsync(currency, cancellationToken);
        var claim = new ExpenseClaim
        {
            ClaimNo = await documentSequenceService.NextExpenseClaimNoAsync(cancellationToken),
            SubmitterId = submitter.Id,
            SubmitterDisplayName = submitter.DisplayName,
            CompanyEntityId = companyEntityId,
            Title = title.Trim(),
            Purpose = purpose?.Trim(),
            ClaimCurrency = normalizedCurrency
        };
        claim.StatusHistory.Add(new ExpenseClaimStatusHistory
        {
            FromStatus = null,
            ToStatus = ExpenseClaimBusinessStatus.Draft,
            ActorId = submitter.Id,
            ActorDisplayName = submitter.DisplayName,
            Reason = "Expense claim draft created."
        });
        dbContext.ExpenseClaims.Add(claim);
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "Created", submitter, after: new
        {
            claim.ClaimNo,
            claim.Title,
            claim.ClaimCurrency,
            claim.CompanyEntityId
        });
        outboxService.Enqueue("ExpenseClaimCreated", new { claim.Id, claim.ClaimNo });
        await dbContext.SaveChangesAsync(cancellationToken);
        return claim;
    }

    public async Task UpdateDraftAsync(
        Guid claimId,
        long expectedVersion,
        string title,
        string? purpose,
        string currency,
        int? companyEntityId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var claim = await OwnedEditableClaimAsync(claimId, actor.Id, cancellationToken);
        if (claim.Version != expectedVersion)
        {
            throw new DbUpdateConcurrencyException("The expense claim changed concurrently.");
        }
        if (companyEntityId.HasValue &&
            !await dbContext.CompanyEntities.AnyAsync(entity => entity.Id == companyEntityId &&
                entity.IsActive && entity.CanOwnProjects, cancellationToken))
        {
            throw new InvalidOperationException("Select an active company with the owning company role.");
        }
        if (claim.Items.Any(item => !item.IsDeleted) && companyEntityId != claim.CompanyEntityId)
        {
            throw new InvalidOperationException("The company entity cannot change after expense items are added.");
        }
        var normalizedCurrency = await currencyService.RequireActiveOrUnchangedAsync(
            currency, claim.ClaimCurrency, cancellationToken);
        if (claim.Items.Any(item => !item.IsDeleted) && normalizedCurrency != claim.ClaimCurrency)
        {
            throw new InvalidOperationException("The claim currency cannot change after expense items are added.");
        }
        var before = new { claim.Title, claim.Purpose, claim.ClaimCurrency, claim.CompanyEntityId };
        claim.Title = title.Trim();
        claim.Purpose = purpose?.Trim();
        claim.ClaimCurrency = normalizedCurrency;
        claim.CompanyEntityId = companyEntityId;
        claim.UpdateTime = DateTime.UtcNow;
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "DraftUpdated", actor, before: before, after: new
        {
            claim.Title,
            claim.Purpose,
            claim.ClaimCurrency,
            claim.CompanyEntityId
        });
        outboxService.Enqueue("ExpenseClaimDraftUpdated", new { claim.Id, claim.ClaimNo });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteItemAsync(
        Guid claimId,
        long itemId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var claim = await OwnedEditableClaimAsync(claimId, actor.Id, cancellationToken);
        var item = await dbContext.ExpenseItems
            .SingleOrDefaultAsync(value => value.Id == itemId && value.ExpenseClaimId == claimId && !value.IsDeleted, cancellationToken)
            ?? throw new KeyNotFoundException("Expense item not found.");
        if (dbContext.Database.IsRelational())
        {
            var expectedVersion = item.Version;
            var updated = await dbContext.ExpenseItems
                .Where(value => value.Id == itemId && value.Version == expectedVersion)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Version, value => value.Version + 1), cancellationToken);
            if (updated != 1) throw new DbUpdateConcurrencyException("The expense item changed concurrently.");
            var property = dbContext.Entry(item).Property(value => value.Version);
            property.CurrentValue = expectedVersion + 1;
            property.OriginalValue = expectedVersion + 1;
            property.IsModified = false;
        }
        var invoiceAllocations = await dbContext.InvoiceAllocations
            .Include(allocation => allocation.InvoiceDocument)
            .Where(allocation => allocation.ExpenseItemId == itemId)
            .ToListAsync(cancellationToken);
        if (invoiceAllocations.Count > 0)
            throw new InvalidOperationException("Expense items with historical invoice allocation records cannot be deleted. Preserve the item and its invoice audit history.");
        var directInvoiceAttachmentIds = await dbContext.InvoiceDocuments
            .Where(document => document.ExpenseItemId == itemId)
            .Select(document => document.PrimaryAttachmentId)
            .ToListAsync(cancellationToken);
        var allocationAttachmentIds = invoiceAllocations.Select(allocation => allocation.InvoiceDocument!.PrimaryAttachmentId)
            .Concat(directInvoiceAttachmentIds).Distinct().ToArray();
        foreach (var allocation in invoiceAllocations.Where(value => value.Status == InvoiceAllocationStatus.Active))
        {
            allocation.Status = InvoiceAllocationStatus.Released;
            allocation.ReleasedAt = DateTime.UtcNow;
        }
        var evidenceLinks = await dbContext.ExpenseItemEvidenceLinks
            .Include(link => link.AttachmentLink)
            .Where(link => link.ExpenseItemId == itemId && link.RemovedAt == null).ToListAsync(cancellationToken);
        var evidenceAttachmentIds = evidenceLinks.Select(link => link.AttachmentLink!.AttachmentId).Distinct().ToArray();
        foreach (var evidenceLink in evidenceLinks) evidenceLink.RemovedAt = DateTime.UtcNow;
        await evidenceCleanupService.RemoveExclusiveClaimEvidenceAsync(
            claimId,
            evidenceAttachmentIds.Concat(allocationAttachmentIds),
            [itemId],
            actor,
            cancellationToken);
        item.IsDeleted = true;
        item.DeletedAt = DateTime.UtcNow;
        item.UpdateTime = DateTime.UtcNow;
        claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
        claim.UpdateTime = DateTime.UtcNow;
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "ItemDeleted", actor, metadata: new
        {
            ItemId = item.Id,
            item.Sequence,
            item.ReimbursableAmount
        });
        outboxService.Enqueue("ExpenseItemDeleted", new { claim.Id, claim.ClaimNo, ItemId = item.Id });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task AddItemAsync(
        Guid claimId,
        DateTime expenseDate,
        string categoryCode,
        string description,
        string? merchant,
        decimal originalAmount,
        string originalCurrency,
        decimal exchangeRate,
        decimal reimbursableAmount,
        string paymentSource,
        int costObjectId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        await AddItemAndReturnAsync(
            claimId, expenseDate, categoryCode, description, merchant, originalAmount, originalCurrency,
            exchangeRate, reimbursableAmount, paymentSource, costObjectId, actor, null, cancellationToken);
    }

    public async Task AddItemAsync(
        Guid claimId,
        DateTime expenseDate,
        string categoryCode,
        string description,
        string? merchant,
        decimal originalAmount,
        string originalCurrency,
        decimal exchangeRate,
        decimal reimbursableAmount,
        string paymentSource,
        int costObjectId,
        User actor,
        ExpenseItemDetailsInput? details,
        CancellationToken cancellationToken = default)
    {
        await AddItemAndReturnAsync(
            claimId, expenseDate, categoryCode, description, merchant, originalAmount, originalCurrency,
            exchangeRate, reimbursableAmount, paymentSource, costObjectId, actor, details, cancellationToken);
    }

    public async Task<ExpenseItem> AddItemAndReturnAsync(
        Guid claimId,
        DateTime expenseDate,
        string categoryCode,
        string description,
        string? merchant,
        decimal originalAmount,
        string originalCurrency,
        decimal exchangeRate,
        decimal reimbursableAmount,
        string paymentSource,
        int costObjectId,
        User actor,
        ExpenseItemDetailsInput? details,
        CancellationToken cancellationToken = default)
    {
        var claim = await OwnedEditableClaimAsync(claimId, actor.Id, cancellationToken);
        if (!ExpenseCategoryCodes.IsSupportedNewCategory(categoryCode))
            throw new InvalidOperationException("Select a supported expense category.");
        if (!ExpensePaymentSourceCodes.IsValidNewSource(paymentSource))
            throw new InvalidOperationException("Select a valid payment source.");
        ExpenseItemDetailValidator.Validate(categoryCode, details);
        if (details?.Transport is { } transport)
            details = details with { Transport = transport with { Origin = transport.Origin.Trim(), Destination = transport.Destination.Trim() } };
        var canonicalLodgingCity = ResolveLodgingCity(details?.Lodging);
        if (expenseDate.Date > DateTime.UtcNow.Date)
        {
            throw new InvalidOperationException("Expense date cannot be in the future.");
        }
        var computedOriginalAmount = categoryCode.Trim() == ExpenseCategoryCodes.PrivateCar;
        var normalizedOriginalCurrency = await currencyService.RequireActiveAsync(originalCurrency, cancellationToken);
        if (computedOriginalAmount)
        {
            var privateCar = details!.PrivateCar!;
            var decimalPlaces = await currencyService.GetDecimalPlacesAsync(normalizedOriginalCurrency, cancellationToken);
            try
            {
                originalAmount = decimal.Round(checked(privateCar.DistanceKm * privateCar.RatePerKm), decimalPlaces, MidpointRounding.AwayFromZero);
            }
            catch (OverflowException)
            {
                throw new InvalidOperationException("Private-car mileage amount is too large.");
            }
        }
        await currencyService.ValidateAmountScaleAsync(
            normalizedOriginalCurrency, originalAmount, "Original amount", cancellationToken: cancellationToken);
        var rateQuote = await exchangeRateService.GetRateAsync(
            normalizedOriginalCurrency, claim.ClaimCurrency, expenseDate, cancellationToken);
        var lockedReimbursableAmount = decimal.Round(
            originalAmount * rateQuote.Rate, 4, MidpointRounding.AwayFromZero);
        if (lockedReimbursableAmount <= 0)
            throw new InvalidOperationException("The converted reimbursable amount must be greater than zero.");
        await currencyService.ValidateAmountScaleAsync(claim.ClaimCurrency, lockedReimbursableAmount, "Reimbursable amount", cancellationToken: cancellationToken);
        var costObject = await RequireUsableCostObjectAsync(claim, costObjectId, actor, cancellationToken);
        if (!claim.CompanyEntityId.HasValue)
        {
            claim.CompanyEntityId = costObject.CompanyEntityId;
        }

        var sequence = (await dbContext.ExpenseItems
            .Where(item => item.ExpenseClaimId == claimId)
            .MaxAsync(item => (int?)item.Sequence, cancellationToken) ?? 0) + 1;
        var item = new ExpenseItem
        {
            Sequence = sequence,
            ExpenseDate = expenseDate.Date,
            CategoryCode = categoryCode.Trim(),
            Description = description.Trim(),
            Merchant = merchant?.Trim(),
            OriginalAmount = originalAmount,
            OriginalCurrency = normalizedOriginalCurrency,
            ExchangeRate = rateQuote.Rate,
            ReimbursableAmount = lockedReimbursableAmount,
            CostObjectId = costObjectId,
            PaymentMethod = paymentSource,
            PaidById = ExpensePaymentSourceCodes.IsEmployeeReimbursable(paymentSource) ? claim.SubmitterId : null,
            PaidByDisplayName = ExpensePaymentSourceCodes.IsEmployeeReimbursable(paymentSource)
                ? claim.SubmitterDisplayName
                : null
        };
        ApplyTypedDetails(item, details, canonicalLodgingCity);
        if ((details?.DynamicFields?.Count ?? 0) > 0)
        {
            var definitions = await dbContext.ExpenseDetailDefinitions.Where(definition =>
                    definition.CompanyEntityId == claim.CompanyEntityId && definition.CategoryCode == item.CategoryCode &&
                    definition.EffectiveFrom <= expenseDate.Date &&
                    (!definition.EffectiveTo.HasValue || definition.EffectiveTo.Value >= expenseDate.Date))
                .ToDictionaryAsync(definition => definition.Id, cancellationToken);
            foreach (var definition in definitions.Values.Where(definition => definition.IsRequired &&
                         details!.DynamicFields!.All(value => value.DefinitionId != definition.Id)))
                throw new InvalidOperationException($"{definition.DisplayName} is required.");
            foreach (var input in details!.DynamicFields!)
            {
                if (!definitions.TryGetValue(input.DefinitionId, out var definition))
                    throw new InvalidOperationException("Select active project-purchase field definitions for this company and date.");
                item.DetailValues.Add(ExpenseRuleManagementService.ParseValue(definition, item.Id, input.Value));
            }
        }
        else if (item.CategoryCode == ExpenseCategoryCodes.ProjectPurchase)
        {
            var requiredDefinition = await dbContext.ExpenseDetailDefinitions.AnyAsync(definition =>
                definition.CompanyEntityId == claim.CompanyEntityId && definition.CategoryCode == item.CategoryCode &&
                definition.IsRequired && definition.EffectiveFrom <= expenseDate.Date &&
                (!definition.EffectiveTo.HasValue || definition.EffectiveTo.Value >= expenseDate.Date), cancellationToken);
            if (requiredDefinition) throw new InvalidOperationException("Required project-purchase detail values must be supplied.");
        }
        claim.Items.Add(item);
        claim.UpdateTime = DateTime.UtcNow;
        var auditTypedDetails = details?.Lodging == null ? details : details with
        {
            Lodging = new ExpenseLodgingInput(
                details.Lodging.CheckInDate,
                details.Lodging.CheckOutDate,
                canonicalLodgingCity!.Name,
                details.Lodging.HotelName.Trim(),
                canonicalLodgingCity.Code)
        };
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "ItemAdded", actor, metadata: new
        {
            item.Sequence,
            item.ExpenseDate,
            item.CategoryCode,
            item.OriginalAmount,
            item.ReimbursableAmount,
            PaymentSource = item.PaymentMethod,
            IncludedInEmployeeReimbursement = ExpensePaymentSourceCodes.IsEmployeeReimbursable(item.PaymentMethod),
            ComputedOriginalAmount = computedOriginalAmount,
            TypedDetails = auditTypedDetails,
            LodgingCityProvince = canonicalLodgingCity?.Province,
            LodgingCityNeedsNormalization = canonicalLodgingCity?.NeedsNormalization,
            CostObjectId = costObjectId,
            RateDefinitionId = rateQuote.DefinitionId,
            rateQuote.IsReciprocal,
            rateQuote.EffectiveFrom,
            Direction = $"{rateQuote.FromCurrencyCode} -> {rateQuote.ToCurrencyCode}",
            Rate = rateQuote.Rate
        });
        outboxService.Enqueue("ExpenseItemAdded", new { claim.Id, claim.ClaimNo, item.Sequence });
        await dbContext.SaveChangesAsync(cancellationToken);
        return item;
    }

    private LodgingCityResolution? ResolveLodgingCity(ExpenseLodgingInput? lodging)
    {
        if (lodging == null) return null;
        if (!string.IsNullOrWhiteSpace(lodging.CityCode))
        {
            var city = cityCatalogService.Resolve(lodging.CityCode)
                ?? throw new InvalidOperationException("Select a valid lodging city from the catalog or clear the city code to use a custom city.");
            return new LodgingCityResolution(city.Name, city.Code, city.Province, false);
        }
        return new LodgingCityResolution(lodging.City.Trim(), null, null, true);
    }

    private static void ApplyTypedDetails(
        ExpenseItem item,
        ExpenseItemDetailsInput? details,
        LodgingCityResolution? lodgingCity)
    {
        if (details?.Lodging != null)
        {
            var city = lodgingCity ?? throw new InvalidOperationException("Lodging city resolution is required.");
            item.LodgingDetail = new ExpenseLodgingDetail
            {
                CheckInDate = details.Lodging.CheckInDate.Date,
                CheckOutDate = details.Lodging.CheckOutDate.Date,
                NightCount = (details.Lodging.CheckOutDate.Date - details.Lodging.CheckInDate.Date).Days,
                City = city.Name,
                CityCode = city.Code,
                CityProvince = city.Province,
                CityNeedsNormalization = city.NeedsNormalization,
                HotelName = details.Lodging.HotelName.Trim()
            };
        }
        if (details?.Transport != null)
            item.TransportDetail = new ExpenseTransportDetail { Origin = details.Transport.Origin, Destination = details.Transport.Destination, Mode = details.Transport.Mode };
        if (details?.Meal != null)
            item.MealDetail = new ExpenseMealDetail
            {
                MealType = details.Meal.MealType.Trim(),
                AttendeeCount = details.Meal.AttendeeCount,
                BusinessPurpose = details.Meal.BusinessPurpose!.Trim(),
                DiningLocation = details.Meal.DiningLocation!.Trim()
            };
        if (details?.PrivateCar != null)
            item.PrivateCarDetail = new ExpensePrivateCarDetail { Origin = details.PrivateCar.Origin.Trim(), Destination = details.PrivateCar.Destination.Trim(), DistanceKm = details.PrivateCar.DistanceKm, RatePerKm = details.PrivateCar.RatePerKm, VehiclePlate = details.PrivateCar.VehiclePlate?.Trim() };
        if (details?.Fuel != null)
            item.FuelDetail = new ExpenseFuelDetail { TaxRate = 0m, Origin = details.Fuel.Origin.Trim(), Destination = details.Fuel.Destination.Trim(), DistanceKm = details.Fuel.DistanceKm };
        if (details?.Toll != null)
            item.TollDetail = new ExpenseTollDetail { Origin = details.Toll.Origin.Trim(), Destination = details.Toll.Destination.Trim() };
        if (details?.Parking != null)
            item.ParkingDetail = new ExpenseParkingDetail { ParkingLocation = details.Parking.ParkingLocation.Trim(), ParkingStartedAt = details.Parking.ParkingStartedAt, ParkingEndedAt = details.Parking.ParkingEndedAt };
        if (details?.RideHailing != null)
            item.RideHailingDetail = new ExpenseRideHailingDetail { PickupLocation = details.RideHailing.PickupLocation.Trim(), DropoffLocation = details.RideHailing.DropoffLocation.Trim() };
    }

    private sealed record LodgingCityResolution(
        string Name,
        string? Code,
        string? Province,
        bool NeedsNormalization);

    public async Task UpdateItemCostObjectAsync(
        Guid claimId,
        long itemId,
        int costObjectId,
        long expectedItemVersion,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var claim = await OwnedEditableClaimAsync(claimId, actor.Id, cancellationToken);
        var item = await dbContext.ExpenseItems.SingleOrDefaultAsync(value =>
                value.Id == itemId && value.ExpenseClaimId == claimId && !value.IsDeleted,
                cancellationToken)
            ?? throw new KeyNotFoundException("Expense item not found.");
        if (item.Version != expectedItemVersion)
            throw new DbUpdateConcurrencyException("The expense item changed concurrently.");
        var costObject = await RequireUsableCostObjectAsync(claim, costObjectId, actor, cancellationToken);
        var beforeCostObjectId = item.CostObjectId;
        item.CostObjectId = costObject.Id;
        item.UpdateTime = DateTime.UtcNow;
        claim.UpdateTime = DateTime.UtcNow;
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "ItemProjectOwnershipChanged", actor, metadata: new
        {
            ItemId = item.Id,
            item.Sequence,
            BeforeCostObjectId = beforeCostObjectId,
            CostObjectId = item.CostObjectId
        });
        outboxService.Enqueue("ExpenseItemProjectOwnershipChanged", new { claim.Id, claim.ClaimNo, ItemId = item.Id, item.CostObjectId });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<CostObject> RequireUsableCostObjectAsync(
        ExpenseClaim claim,
        int costObjectId,
        User actor,
        CancellationToken cancellationToken)
    {
        var costObject = await dbContext.CostObjects.Include(value => value.Project)
            .SingleOrDefaultAsync(value => value.Id == costObjectId && value.IsActive, cancellationToken)
            ?? throw new InvalidOperationException("Select an active project cost object.");
        var project = costObject.Project;
        if (project?.Status != ProjectStatus.Active)
            throw new InvalidOperationException("Expenses can only use active projects.");
        if (project.CreatedById != actor.Id && project.ManagerId != actor.Id &&
            !await dbContext.ProjectMembers.AnyAsync(member =>
                member.ProjectId == project.Id && member.UserId == actor.Id && member.IsActive,
                cancellationToken))
            throw new UnauthorizedAccessException("You can only use projects you participate in.");
        if (claim.CompanyEntityId.HasValue && costObject.CompanyEntityId != claim.CompanyEntityId)
            throw new InvalidOperationException("The owning project must belong to the claim company entity.");
        return costObject;
    }

    public async Task SubmitAsync(
        Guid claimId,
        long expectedVersion,
        User submitter,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        var claim = await dbContext.ExpenseClaims
            .Include(item => item.ApprovalTasks)
            .Include(item => item.Items).ThenInclude(item => item.TransportDetail)
            .Include(item => item.Items).ThenInclude(item => item.LodgingDetail)
            .Include(item => item.Items).ThenInclude(item => item.MealDetail)
            .Include(item => item.Items).ThenInclude(item => item.PrivateCarDetail)
            .Include(item => item.Items).ThenInclude(item => item.FuelDetail)
            .Include(item => item.Items).ThenInclude(item => item.TollDetail)
            .Include(item => item.Items).ThenInclude(item => item.ParkingDetail)
            .Include(item => item.Items).ThenInclude(item => item.RideHailingDetail)
            .Include(item => item.Items).ThenInclude(item => item.CostObject)!.ThenInclude(costObject => costObject!.Project)
            .Include(item => item.Items).ThenInclude(item => item.CostAllocations).ThenInclude(allocation => allocation.CostObject)!.ThenInclude(costObject => costObject!.Project)
            .SingleOrDefaultAsync(item => item.Id == claimId && item.SubmitterId == submitter.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Expense claim not found.");
        if (claim.Version != expectedVersion)
        {
            throw new DbUpdateConcurrencyException("The expense claim changed concurrently.");
        }
        if (claim.BusinessStatus is not (ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn))
        {
            throw new InvalidOperationException("Only draft, returned, or withdrawn claims can be submitted.");
        }
        var activeItems = claim.Items.Where(item => !item.IsDeleted).ToList();
        if (activeItems.Count == 0)
        {
            throw new InvalidOperationException("Add at least one expense item before submitting.");
        }
        if (!claim.CompanyEntityId.HasValue)
        {
            throw new InvalidOperationException("A company entity is required before submitting.");
        }
        var employeeItems = activeItems.Where(item => ExpensePaymentSourceCodes.IsEmployeeReimbursable(item.PaymentMethod)).ToList();
        var payeeIds = employeeItems.Select(item => GetEffectivePayeeId(item, claim.SubmitterId)).Distinct().ToList();
        if (payeeIds.Count > 1)
        {
            throw new InvalidOperationException("All employee-reimbursable items in one expense claim must use the same payee.");
        }
        var payeeId = payeeIds.SingleOrDefault();
        foreach (var item in activeItems)
        {
            if (item.ExpenseDate.Date > DateTime.UtcNow.Date)
            {
                throw new InvalidOperationException("Expense date cannot be in the future.");
            }
            var costObject = item.ResolveOwningCostObject();
            if (costObject == null)
                throw new InvalidOperationException($"Select one owning project for expense item #{item.Sequence} before submitting.");
            if (costObject.Project?.Status != ProjectStatus.Active || costObject.CompanyEntityId != claim.CompanyEntityId)
                throw new InvalidOperationException("All owning projects must be active and belong to the claim company entity.");
            var project = costObject.Project;
            var canUse = project.CreatedById == submitter.Id ||
                         project.ManagerId == submitter.Id ||
                         await dbContext.ProjectMembers.AnyAsync(member =>
                             member.ProjectId == project.Id && member.UserId == submitter.Id && member.IsActive,
                             cancellationToken);
            if (!canUse)
                throw new UnauthorizedAccessException($"You no longer have access to project {project.Code}.");
        }

        await RequireInvoiceAttachmentsForRecognitionAsync(claim.Id, activeItems.Select(item => item.Id).ToArray(), cancellationToken);

        var standards = (await dbContext.ExpenseStandards.Where(standard =>
                standard.CompanyEntityId == claim.CompanyEntityId && standard.Currency == claim.ClaimCurrency)
            .ToListAsync(cancellationToken))
            .Where(standard => ExpenseStandardPolicy.IsSupportedBasis(standard.CategoryCode, standard.LimitBasis))
            .ToList();
        var evaluationBatchId = Guid.NewGuid();
        var evaluations = new List<ExpenseStandardEvaluation>();
        foreach (var item in activeItems)
        {
            var standard = standards.Where(value => value.CategoryCode == item.CategoryCode &&
                    value.EffectiveFrom <= item.ExpenseDate.Date && (!value.EffectiveTo.HasValue || value.EffectiveTo.Value >= item.ExpenseDate.Date))
                .OrderByDescending(value => value.EffectiveFrom).ThenByDescending(value => value.RuleVersion).FirstOrDefault();
            if (standard == null) continue;
            var units = standard.LimitBasis switch
            {
                ExpenseLimitBasis.PerItem => 1m,
                ExpenseLimitBasis.PerNight when item.CategoryCode == ExpenseCategoryCodes.Lodging => item.LodgingDetail?.NightCount ?? 0,
                ExpenseLimitBasis.PerAttendee when item.CategoryCode == ExpenseCategoryCodes.Meal => item.MealDetail?.AttendeeCount ?? 0,
                ExpenseLimitBasis.PerKilometre when item.CategoryCode == ExpenseCategoryCodes.PrivateCar => item.PrivateCarDetail?.DistanceKm ?? 0,
                _ => 0
            };
            if (units <= 0) throw new InvalidOperationException($"Expense item {item.Sequence} lacks details required by its {standard.LimitBasis} standard.");
            var allowed = decimal.Round(standard.LimitAmount * units, 4, MidpointRounding.AwayFromZero);
            var breach = item.ReimbursableAmount > allowed;
            var evaluation = new ExpenseStandardEvaluation
            {
                EvaluationBatchId = evaluationBatchId, ExpenseClaimId = claim.Id, ExpenseItemId = item.Id,
                ExpenseStandardId = standard.Id, RuleVersion = standard.RuleVersion, CategoryCode = item.CategoryCode,
                Currency = claim.ClaimCurrency, LimitBasis = standard.LimitBasis, UnitCount = units,
                LimitAmount = standard.LimitAmount, AllowedAmount = allowed, ActualAmount = item.ReimbursableAmount,
                Severity = standard.Severity, IsBreach = breach,
                ResultMessage = breach
                    ? $"Item {item.Sequence} exceeds the {standard.LimitBasis} limit of {claim.ClaimCurrency} {allowed:N2}."
                    : $"Item {item.Sequence} is within the {standard.LimitBasis} limit of {claim.ClaimCurrency} {allowed:N2}."
            };
            evaluations.Add(evaluation);
        }
        if (evaluations.Any(value => value.IsBreach && value.Severity == ExpenseStandardSeverity.Block))
            throw new InvalidOperationException(string.Join(" ", evaluations.Where(value => value.IsBreach && value.Severity == ExpenseStandardSeverity.Block).Select(value => value.ResultMessage)));
        dbContext.ExpenseStandardEvaluations.AddRange(evaluations);
        var priorInvoiceValidationIssues = await dbContext.ExpenseInvoiceValidationIssues
            .Where(issue => issue.ExpenseClaimId == claim.Id)
            .ToListAsync(cancellationToken);
        dbContext.ExpenseInvoiceValidationIssues.RemoveRange(priorInvoiceValidationIssues);

        var previous = claim.BusinessStatus;
        claim.SubmittedTotal = activeItems.Sum(item => item.ReimbursableAmount);
        claim.BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition;
        claim.ApprovalStatus = ExpenseApprovalStatus.NotStarted;
        claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
        claim.SubmittedAt = DateTime.UtcNow;
        claim.UpdateTime = DateTime.UtcNow;
        AppendStatus(claim, previous, claim.BusinessStatus, submitter, "Submitted for automatic invoice recognition.");
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "SubmittedForInvoiceRecognition", submitter, after: new
        {
            claim.ClaimNo,
            claim.SubmittedTotal,
            EvaluationBatchId = evaluationBatchId,
            StandardWarnings = evaluations.Count(value => value.IsBreach && value.Severity == ExpenseStandardSeverity.Warning)
        });
        outboxService.Enqueue("ExpenseClaimSubmittedForInvoiceRecognition", new { claim.Id, claim.ClaimNo, claim.SubmittedTotal });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task WithdrawAsync(Guid claimId, User submitter, CancellationToken cancellationToken = default)
    {
        var claim = await dbContext.ExpenseClaims.Include(item => item.ApprovalTasks)
            .SingleOrDefaultAsync(item => item.Id == claimId && item.SubmitterId == submitter.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Expense claim not found.");
        if (claim.BusinessStatus is not (ExpenseClaimBusinessStatus.InvoiceRecognition or ExpenseClaimBusinessStatus.ProjectApproval or ExpenseClaimBusinessStatus.FinanceReview))
        {
            throw new InvalidOperationException("Only claims awaiting invoice recognition or approval can be withdrawn.");
        }
        if (claim.ApprovalTasks.Any(task => task.StepType == ExpenseApprovalStepType.Finance && task.Status == ExpenseApprovalTaskStatus.Approved))
        {
            throw new InvalidOperationException("Finance-approved claims cannot be withdrawn.");
        }
        foreach (var task in claim.ApprovalTasks.Where(task => task.Status is ExpenseApprovalTaskStatus.Pending or ExpenseApprovalTaskStatus.Waiting))
        {
            task.Status = ExpenseApprovalTaskStatus.Cancelled;
        }
        var previous = claim.BusinessStatus;
        claim.BusinessStatus = ExpenseClaimBusinessStatus.Withdrawn;
        claim.ApprovalStatus = ExpenseApprovalStatus.Cancelled;
        claim.UpdateTime = DateTime.UtcNow;
        AppendStatus(claim, previous, claim.BusinessStatus, submitter, "Withdrawn by submitter.");
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "Withdrawn", submitter);
        outboxService.Enqueue("ExpenseClaimWithdrawn", new { claim.Id, claim.ClaimNo });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task ActOnTaskAsync(
        long taskId,
        ExpenseApprovalTaskStatus action,
        string comment,
        User actor,
        bool canApproveFinance,
        decimal? approvedTotal = null,
        CancellationToken cancellationToken = default)
    {
        if (action is not (ExpenseApprovalTaskStatus.Approved or ExpenseApprovalTaskStatus.Returned or ExpenseApprovalTaskStatus.Rejected))
        {
            throw new InvalidOperationException("Invalid approval action.");
        }
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        var task = await dbContext.ExpenseApprovalTasks
            .Include(item => item.ExpenseClaim)!.ThenInclude(claim => claim!.ApprovalTasks)
            .Include(item => item.ExpenseClaim)!.ThenInclude(claim => claim!.Items).ThenInclude(item => item.NoInvoiceException)
            .Include(item => item.ExpenseClaim)!.ThenInclude(claim => claim!.Items).ThenInclude(item => item.CostAllocations)
            .SingleOrDefaultAsync(item => item.Id == taskId, cancellationToken)
            ?? throw new KeyNotFoundException("Approval task not found.");
        var claim = task.ExpenseClaim!;
        if (task.Status != ExpenseApprovalTaskStatus.Pending)
        {
            throw new InvalidOperationException("Only pending tasks can be processed.");
        }
        if (task.StepType == ExpenseApprovalStepType.ProjectManager && task.AssigneeUserId != actor.Id)
        {
            throw new UnauthorizedAccessException("This approval task is assigned to another user.");
        }
        if (task.StepType == ExpenseApprovalStepType.Finance && !canApproveFinance)
        {
            throw new UnauthorizedAccessException("Finance approval permission is required.");
        }
        var activeItems = claim.Items.Where(item => !item.IsDeleted).ToList();
        var reimbursableItems = activeItems
            .Where(item => ExpensePaymentSourceCodes.IsEmployeeReimbursable(item.PaymentMethod))
            .ToList();
        if (claim.SubmitterId == actor.Id || reimbursableItems.Any(item => item.PaidById == actor.Id))
        {
            throw new InvalidOperationException("You cannot act on an expense claim that you submitted or that is payable to you.");
        }
        if (action == ExpenseApprovalTaskStatus.Approved)
        {
            var payeeIds = reimbursableItems
                .Select(item => GetEffectivePayeeId(item, claim.SubmitterId)).Distinct().ToList();
            if (payeeIds.Count > 1)
            {
                throw new InvalidOperationException("All employee-reimbursable items in one expense claim must use the same payee.");
            }
        }

        if (action == ExpenseApprovalTaskStatus.Approved && task.StepType == ExpenseApprovalStepType.Finance)
            await ExpenseInvoiceCompliance.RequireAsync(dbContext, claim.Id, cancellationToken);

        task.Status = action;
        task.ActedById = actor.Id;
        task.ActedByDisplayName = actor.DisplayName;
        task.Comment = comment.Trim();
        task.ActedAt = DateTime.UtcNow;
        var previous = claim.BusinessStatus;
        if (action == ExpenseApprovalTaskStatus.Returned)
        {
            CancelOtherTasks(claim, task.Id);
            claim.BusinessStatus = ExpenseClaimBusinessStatus.Returned;
            claim.ApprovalStatus = ExpenseApprovalStatus.Returned;
        }
        else if (action == ExpenseApprovalTaskStatus.Rejected)
        {
            CancelOtherTasks(claim, task.Id);
            claim.BusinessStatus = ExpenseClaimBusinessStatus.Rejected;
            claim.ApprovalStatus = ExpenseApprovalStatus.Rejected;
        }
        else if (task.StepType == ExpenseApprovalStepType.ProjectManager &&
                 claim.ApprovalTasks.Where(value =>
                         value.Attempt == task.Attempt &&
                         value.StepType == ExpenseApprovalStepType.ProjectManager)
                     .All(value => value.Id == task.Id || value.Status == ExpenseApprovalTaskStatus.Approved))
        {
            var financeTask = claim.ApprovalTasks.Single(value =>
                value.Attempt == task.Attempt && value.StepType == ExpenseApprovalStepType.Finance);
            financeTask.Status = ExpenseApprovalTaskStatus.Pending;
            claim.BusinessStatus = ExpenseClaimBusinessStatus.FinanceReview;
        }
        else if (task.StepType == ExpenseApprovalStepType.Finance)
        {
            claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Compliant;
            var submittedTotal = claim.SubmittedTotal ?? 0;
            var finalTotal = approvedTotal ?? submittedTotal;
            if (finalTotal <= 0 || finalTotal > submittedTotal)
            {
                throw new InvalidOperationException("Approved total must be greater than zero and no more than the submitted total.");
            }
            await currencyService.ValidateAmountScaleAsync(claim.ClaimCurrency, finalTotal, "Approved total", cancellationToken: cancellationToken);
            claim.ApprovedTotal = finalTotal;
            claim.ApprovedAt = DateTime.UtcNow;
            claim.BusinessStatus = ExpenseClaimBusinessStatus.PaymentPending;
            claim.ApprovalStatus = ExpenseApprovalStatus.Approved;
            claim.PaymentStatus = ExpensePaymentStatus.Pending;
            claim.FinanceComment = comment.Trim();
            await projectFinanceService.CommitExpenseClaimAsync(claim, actor, cancellationToken);
            await projectFinanceService.ConvertCompanyPaidExpenseClaimToActualAsync(claim.Id, actor, cancellationToken);
            var payment = await paymentService.CreateForApprovedExpenseClaimAsync(claim, actor, cancellationToken);
            if (payment == null)
            {
                claim.BusinessStatus = ExpenseClaimBusinessStatus.Paid;
                claim.PaymentStatus = ExpensePaymentStatus.Paid;
                claim.PaidAt = DateTime.UtcNow;
                auditService.Append("ExpenseClaim", claim.Id.ToString(), "CompletedWithoutEmployeePayment", actor, metadata: new
                {
                    PaymentSource = ExpensePaymentSourceCodes.CompanyBankTransfer,
                    claim.ApprovedTotal
                });
                outboxService.Enqueue("ExpenseClaimCompleted", new { claim.Id, claim.ClaimNo, EmployeePaymentAmount = 0m });
            }
        }
        claim.UpdateTime = DateTime.UtcNow;
        if (claim.BusinessStatus != previous)
        {
            AppendStatus(claim, previous, claim.BusinessStatus, actor, comment);
        }
        auditService.Append("ExpenseClaim", claim.Id.ToString(), $"Task{action}", actor, metadata: new
        {
            TaskId = task.Id,
            Step = task.StepType.ToString(),
            task.ProjectId,
            ApprovedTotal = approvedTotal
        });
        outboxService.Enqueue("ExpenseApprovalTaskActed", new
        {
            claim.Id,
            claim.ClaimNo,
            TaskId = task.Id,
            Action = action.ToString(),
            Status = claim.BusinessStatus.ToString()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task RequireInvoiceAttachmentsForRecognitionAsync(
        Guid claimId,
        IReadOnlyCollection<long> itemIds,
        CancellationToken cancellationToken)
    {
        var documents = await dbContext.InvoiceDocuments.AsNoTracking()
            .Where(document => document.ExpenseClaimId == claimId && document.ExpenseItemId.HasValue &&
                               dbContext.AttachmentLinks.Any(link => link.AttachmentId == document.PrimaryAttachmentId &&
                                   link.OwnerType == AttachmentOwnerType.ExpenseClaim && link.OwnerId == claimId.ToString() &&
                                   link.Category == AttachmentCategory.Invoice && link.RemovedAt == null))
            .Select(document => new
            {
                document.ExpenseItemId,
                document.PrimaryAttachmentId,
                OriginalFileName = document.PrimaryAttachment!.OriginalFileName
            })
            .ToListAsync(cancellationToken);
        if (documents.Count == 0 || documents.Any(document => !itemIds.Contains(document.ExpenseItemId!.Value) ||
                                                        !IsRecognizableInvoiceExtension(document.OriginalFileName)) ||
            itemIds.Any(itemId => documents.All(document => document.ExpenseItemId != itemId)))
            throw new InvalidOperationException(ExpenseInvoiceCompliance.SubmissionRequiredMessage);

        var attachmentIds = documents.Select(document => document.PrimaryAttachmentId).Distinct().ToArray();
        var activeInvoiceAttachmentIds = await dbContext.AttachmentLinks.AsNoTracking()
            .Where(link => attachmentIds.Contains(link.AttachmentId) &&
                           link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                           link.OwnerId == claimId.ToString() &&
                           link.Category == AttachmentCategory.Invoice &&
                           link.RemovedAt == null &&
                           link.Attachment != null && link.Attachment.DeletedAt == null &&
                           link.Attachment.StorageArea == AttachmentStorageArea.Vault &&
                           link.Attachment.ScanStatus != AttachmentScanStatus.Rejected)
            .Select(link => link.AttachmentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (attachmentIds.Any(id => !activeInvoiceAttachmentIds.Contains(id)))
            throw new InvalidOperationException(ExpenseInvoiceCompliance.SubmissionRequiredMessage);
    }

    private static bool IsRecognizableInvoiceExtension(string fileName) =>
        Path.GetExtension(fileName) is ".pdf" or ".ofd";

    private static string GetEffectivePayeeId(ExpenseItem item, string submitterId)
    {
        if (item.PaidById != null) return item.PaidById;
        if (!string.IsNullOrWhiteSpace(item.PaidByDisplayName))
            throw new InvalidOperationException("A recorded reimbursement payer no longer exists. Return the claim and explicitly reassign its expense items.");
        return submitterId;
    }

    private async Task<ExpenseClaim> OwnedEditableClaimAsync(
        Guid claimId,
        string userId,
        CancellationToken cancellationToken)
    {
        var claim = await dbContext.ExpenseClaims.Include(item => item.Items)
            .SingleOrDefaultAsync(item => item.Id == claimId && item.SubmitterId == userId, cancellationToken)
            ?? throw new KeyNotFoundException("Expense claim not found.");
        if (claim.BusinessStatus is not (ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn))
        {
            throw new InvalidOperationException("Only draft, returned, or withdrawn claims can be edited.");
        }
        return claim;
    }

    private static void CancelOtherTasks(ExpenseClaim claim, long actedTaskId)
    {
        foreach (var task in claim.ApprovalTasks.Where(value =>
                     value.Id != actedTaskId &&
                     value.Status is ExpenseApprovalTaskStatus.Pending or ExpenseApprovalTaskStatus.Waiting))
        {
            task.Status = ExpenseApprovalTaskStatus.Cancelled;
        }
    }

    private static void AppendStatus(
        ExpenseClaim claim,
        ExpenseClaimBusinessStatus? from,
        ExpenseClaimBusinessStatus to,
        User actor,
        string? reason)
    {
        claim.StatusHistory.Add(new ExpenseClaimStatusHistory
        {
            FromStatus = from,
            ToStatus = to,
            ActorId = actor.Id,
            ActorDisplayName = actor.DisplayName,
            Reason = reason
        });
    }
}
