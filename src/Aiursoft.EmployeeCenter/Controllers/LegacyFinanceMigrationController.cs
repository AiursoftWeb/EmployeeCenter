using Aiursoft.EmployeeCenter.Localization;
using System.Text;
using System.Text.Json;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.LegacyFinanceMigrationViewModels;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize(Policy = AppPermissionNames.CanMigrateLegacyFinance)]
[LimitPerMin]
public class LegacyFinanceMigrationController(
    EmployeeCenterDbContext dbContext,
    LegacyFinanceMigrationService migrationService,
    LegacyCutoverPolicy cutoverPolicy,
    UserManager<User> userManager) : Controller
{
    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 3,
        CascadedLinksGroupName = "Finance",
        CascadedLinksIcon = "database-cog",
        CascadedLinksOrder = 6,
        LinkText = "Legacy Finance Migration",
        LinkOrder = 9)]
    [FinancePageTitle("Legacy Finance Migration")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var batches = await dbContext.LegacyMigrationBatches.AsNoTracking()
            .OrderByDescending(batch => batch.CreationTime).Take(100).ToListAsync(cancellationToken);
        return this.StackView(new IndexViewModel
        {
            Batches = batches,
            MigrationEnabled = await cutoverPolicy.IsMigrationEnabledAsync(),
            ReimbursementWritesEnabled = await cutoverPolicy.AreWritesEnabledAsync(LegacyMigrationSourceKind.Reimbursement),
            CollectionWritesEnabled = await cutoverPolicy.AreWritesEnabledAsync(LegacyMigrationSourceKind.CollectionRecord)
        });
    }

    [FinancePageTitle("Migration Batch")]
    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
        var batch = await dbContext.LegacyMigrationBatches.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (batch == null) return NotFound();
        var records = await dbContext.LegacyMigrationRecords.AsNoTracking().Where(item => item.BatchId == id)
            .OrderBy(item => item.CreationTime).ToListAsync(cancellationToken);
        return this.StackView(new DetailsViewModel { Batch = batch, Records = records });
    }

    [FinancePageTitle("Migration Failures")]
    public async Task<IActionResult> Failures(Guid id, CancellationToken cancellationToken)
    {
        var batch = await dbContext.LegacyMigrationBatches.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (batch == null) return NotFound();
        var failures = await dbContext.LegacyMigrationFailures.AsNoTracking().Where(item => item.BatchId == id)
            .OrderBy(item => item.OccurredAt).ToListAsync(cancellationToken);
        return this.StackView(new FailuresViewModel { Batch = batch, Failures = failures });
    }

    [FinancePageTitle("Migration Reconciliation")]
    public async Task<IActionResult> Reconciliation(Guid id, CancellationToken cancellationToken)
    {
        try { return this.StackView(new ReconciliationViewModel { Report = await migrationService.ReconcileAsync(id, cancellationToken) }); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    public async Task<IActionResult> ExportJson(Guid id, CancellationToken cancellationToken)
    {
        try { return Json(await migrationService.ReconcileAsync(id, cancellationToken)); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    public async Task<IActionResult> ExportCsv(Guid id, CancellationToken cancellationToken)
    {
        LegacyReconciliationReport report;
        try { report = await migrationService.ReconcileAsync(id, cancellationToken); }
        catch (KeyNotFoundException) { return NotFound(); }
        var builder = new StringBuilder("side,status,currency,count,total\n");
        foreach (var item in report.Source) builder.AppendLine($"source,{Csv(item.Status)},{Csv(item.Currency)},{item.Count},{item.Total}");
        foreach (var item in report.Target) builder.AppendLine($"target,{Csv(item.Status)},{Csv(item.Currency)},{item.Count},{item.Total}");
        return File(Encoding.UTF8.GetBytes(builder.ToString()), "text/csv", $"legacy-reconciliation-{id}.csv");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> DryRunReimbursements(ReimbursementRunViewModel model, CancellationToken cancellationToken) =>
        RunReimbursements(model, LegacyMigrationMode.DryRun, cancellationToken);

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> ApplyReimbursements(ReimbursementRunViewModel model, CancellationToken cancellationToken) =>
        RunReimbursements(model, LegacyMigrationMode.Apply, cancellationToken);

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> DryRunCollections(CollectionRunViewModel model, CancellationToken cancellationToken) =>
        RunCollections(model, LegacyMigrationMode.DryRun, cancellationToken);

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> ApplyCollections(CollectionRunViewModel model, CancellationToken cancellationToken) =>
        RunCollections(model, LegacyMigrationMode.Apply, cancellationToken);

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Retry(Guid id, CancellationToken cancellationToken)
    {
        var failedRecord = await dbContext.LegacyMigrationRecords.AsNoTracking()
            .Include(record => record.Batch).Include(record => record.Failures).Where(record => record.Id == id &&
                (record.Outcome == LegacyMigrationOutcome.Failed || record.Outcome == LegacyMigrationOutcome.Conflict))
            .SingleOrDefaultAsync(cancellationToken);
        if (failedRecord?.Batch == null) return NotFound();
        if (failedRecord.Outcome == LegacyMigrationOutcome.Conflict)
            return Conflict("Fingerprint/config conflicts require reviewed current mappings; a successful target is immutable.");
        var sourceId = int.Parse(failedRecord.LegacyId);
        var request = BuildRetryRequest(failedRecord.Batch, sourceId);
        if (request != null)
        {
            var roots = ReadApprovedRoots(failedRecord.Batch.SafeConfigSummaryJson);
            request = request.SourceKind == LegacyMigrationSourceKind.Reimbursement
                ? request with { Reimbursement = request.Reimbursement! with { ApprovedAttachmentRoots = roots } }
                : request with { Collection = request.Collection! with { ApprovedAttachmentRoots = roots } };
        }
        if (request != null && failedRecord.Failures.Any(failure => failure.Stage == LegacyMigrationStage.Attachment))
        {
            var evidenceBatch = await dbContext.LegacyMigrationBatches.AsNoTracking()
                .Where(batch => batch.SourceKind == failedRecord.Batch.SourceKind && batch.Mode == LegacyMigrationMode.DryRun &&
                    batch.MappingVersion == failedRecord.Batch.MappingVersion && batch.EvidenceConfigHash == failedRecord.Batch.EvidenceConfigHash &&
                    dbContext.LegacyMigrationRecords.Any(record => record.BatchId == batch.Id && record.LegacyId == failedRecord.LegacyId &&
                        record.Outcome == LegacyMigrationOutcome.Succeeded && record.AttachmentEvidenceJson != null))
                .OrderByDescending(batch => batch.CreationTime).FirstOrDefaultAsync(cancellationToken);
            if (evidenceBatch != null) request = request with { EvidenceBatchId = evidenceBatch.Id };
        }
        if (request == null)
            return Conflict("The sanitized batch summary does not contain enough explicit mapping data for a safe retry.");
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Forbid();
        try
        {
            var result = await migrationService.RunAsync(request, user, cancellationToken);
            return RedirectToAction(nameof(Details), new { id = result.BatchId });
        }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        catch (InvalidOperationException exception) { return Conflict(exception.Message); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Abandon(Guid id, CancellationToken cancellationToken)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Forbid();
        try
        {
            await migrationService.AbandonBatchAsync(id, user, cancellationToken);
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException exception) { return Conflict(exception.Message); }
        catch (DbUpdateConcurrencyException) { return Conflict("The migration batch changed concurrently."); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> FinalizeCutover(FinalizeViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest("Confirmation token FINALIZE-READ-ONLY is required.");
        if (!await cutoverPolicy.IsMigrationEnabledAsync()) return Conflict("Legacy finance migration is disabled.");
        var actor = await userManager.GetUserAsync(User);
        if (actor == null) return Forbid();
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        try
        {
            var reports = new List<LegacyReconciliationReport>();
            foreach (var source in Enum.GetValues<LegacyMigrationSourceKind>())
            {
                if (await cutoverPolicy.AreWritesEnabledAsync(source))
                    return Conflict($"Final cutover requires {source} legacy source writes to be frozen.");
                await cutoverPolicy.ValidateFinalizationConfigurationAsync(source);
                var sourceReport = await migrationService.ReconcileForFinalizationAsync(source, persistReport: false, cancellationToken);
                reports.Add(sourceReport);
                if (sourceReport.InvariantErrors.Count > 0 || sourceReport.Failed > 0 || sourceReport.UnresolvedReferences > 0 || sourceReport.MissingAttachments > 0)
                    return Conflict(string.Join(" ", sourceReport.InvariantErrors.Prepend($"Final cutover is blocked by {source} source-level reconciliation.")));
            }
            dbContext.ChangeTracker.Clear();
            foreach (var source in Enum.GetValues<LegacyMigrationSourceKind>())
                await cutoverPolicy.FinalizeAsync(source, actor, "p7-v2", cancellationToken);
            dbContext.ChangeTracker.Clear();
            foreach (var report in reports.Where(report => report.BatchId != Guid.Empty))
            {
                var batch = await dbContext.LegacyMigrationBatches
                    .Where(item => item.Id == report.BatchId).SingleAsync(cancellationToken);
                if (batch.Status is not (LegacyMigrationBatchStatus.Completed or LegacyMigrationBatchStatus.CompletedWithFailures))
                    throw new DbUpdateConcurrencyException("A reconciled migration batch changed before finalization.");
                batch.Status = LegacyMigrationBatchStatus.Finalized;
                batch.EndedAt ??= DateTime.UtcNow;
                batch.UpdateTime = DateTime.UtcNow;
                batch.ReconciliationJson = LegacyMigrationHashing.SafeJson(report);
            }
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            var requestedBatchId = reports.Single(report => report.SourceKind == model.SourceKind).BatchId;
            return requestedBatchId == Guid.Empty ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Details), new { id = requestedBatchId });
        }
        catch (KeyNotFoundException exception) { return Conflict(exception.Message); }
        catch (InvalidOperationException exception) { return Conflict(exception.Message); }
        catch (DbUpdateException) { return Conflict("Final cutover changed concurrently; no partial marker was committed."); }
    }

    private async Task<IActionResult> RunReimbursements(ReimbursementRunViewModel model, LegacyMigrationMode mode, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        if (Encoding.UTF8.GetByteCount(model.CategoryMappingsJson) > LegacyMigrationJson.MaxInputBytes)
            return BadRequest("CategoryMappingsJson must not exceed 1 MiB.");
        Dictionary<string, string> mappings;
        try { mappings = LegacyMigrationJson.Deserialize<Dictionary<string, string>>(model.CategoryMappingsJson) ?? []; }
        catch (JsonException) { return BadRequest("CategoryMappingsJson must be a JSON string-to-string object."); }
        if (mappings.Count > model.BatchSize)
            return BadRequest("Category mapping count must not exceed BatchSize.");
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Forbid();
        try
        {
            var result = await migrationService.RunAsync(new LegacyMigrationRunRequest(
                LegacyMigrationSourceKind.Reimbursement, mode, model.BatchSize, model.Cursor, ParseIds(model.LegacyIds),
                new LegacyReimbursementOptions(model.CostObjectId, mappings, model.ExplicitFallbackCategory,
                    model.MappingVersion, ParseLines(model.ApprovedAttachmentRoots)), null, EvidenceBatchId: model.EvidenceBatchId), user, cancellationToken);
            return RedirectToAction(nameof(Details), new { id = result.BatchId });
        }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        catch (InvalidOperationException exception) { return Conflict(exception.Message); }
    }

    private async Task<IActionResult> RunCollections(CollectionRunViewModel model, LegacyMigrationMode mode, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        if (Encoding.UTF8.GetByteCount(model.RecordMappingsJson) > LegacyMigrationJson.MaxInputBytes)
            return BadRequest("RecordMappingsJson must not exceed 1 MiB.");
        Dictionary<int, LegacyCollectionMapping> mappings;
        try { mappings = LegacyMigrationJson.Deserialize<Dictionary<int, LegacyCollectionMapping>>(model.RecordMappingsJson) ?? []; }
        catch (JsonException) { return BadRequest("RecordMappingsJson must be a JSON object keyed by legacy record ID."); }
        if (mappings.Count > model.BatchSize)
            return BadRequest("Collection mapping count must not exceed BatchSize.");
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Forbid();
        try
        {
            var result = await migrationService.RunAsync(new LegacyMigrationRunRequest(
                LegacyMigrationSourceKind.CollectionRecord, mode, model.BatchSize, model.Cursor, ParseIds(model.LegacyIds), null,
                new LegacyCollectionOptions(mappings, model.MappingVersion, ParseLines(model.ApprovedAttachmentRoots)), EvidenceBatchId: model.EvidenceBatchId), user, cancellationToken);
            return RedirectToAction(nameof(Details), new { id = result.BatchId });
        }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        catch (InvalidOperationException exception) { return Conflict(exception.Message); }
    }

    internal static LegacyMigrationRunRequest? BuildRetryRequest(LegacyMigrationBatch batch, int sourceId)
    {
        using var document = JsonDocument.Parse(batch.SafeConfigSummaryJson);
        var root = document.RootElement;
        if (batch.SourceKind == LegacyMigrationSourceKind.Reimbursement)
        {
            if (!root.TryGetProperty("costObjectId", out var costObjectId) || !root.TryGetProperty("categoryMappings", out var categories)) return null;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in categories.EnumerateArray()) map[pair.GetProperty("key").GetString()!] = pair.GetProperty("value").GetString()!;
            var fallback = root.TryGetProperty("explicitFallbackCategory", out var fallbackElement) && fallbackElement.ValueKind == JsonValueKind.String
                ? fallbackElement.GetString() : null;
            return new LegacyMigrationRunRequest(batch.SourceKind, batch.Mode, 1, null, [sourceId],
                new LegacyReimbursementOptions(costObjectId.GetInt32(), map, fallback, batch.MappingVersion, []), null);
        }
        if (!root.TryGetProperty("recordMappings", out var mappings)) return null;
        var mappingElement = mappings.EnumerateArray().SingleOrDefault(item => item.GetProperty("legacyRecordId").GetInt32() == sourceId);
        if (mappingElement.ValueKind == JsonValueKind.Undefined) return null;
        var mapping = LegacyMigrationJson.Deserialize<LegacyCollectionMapping>(mappingElement.GetRawText());
        return mapping == null ? null : new LegacyMigrationRunRequest(batch.SourceKind, batch.Mode, 1, null, [sourceId], null,
            new LegacyCollectionOptions(new Dictionary<int, LegacyCollectionMapping> { [sourceId] = mapping }, batch.MappingVersion, []));
    }

    private static IReadOnlyList<string> ReadApprovedRoots(string safeSummary)
    {
        using var document = JsonDocument.Parse(safeSummary);
        if (!document.RootElement.TryGetProperty("approvedAttachmentRoots", out var roots)) return [];
        return roots.EnumerateArray().Select(item => item.GetString()).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item!).ToList();
    }

    private static IReadOnlyList<int>? ParseIds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return value.Split([',', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Distinct().ToArray(); }
        catch (FormatException) { throw new ArgumentException("Legacy IDs must be integers separated by commas or whitespace."); }
    }

    private static IReadOnlyList<string> ParseLines(string? value) => string.IsNullOrWhiteSpace(value)
        ? [] : value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}
