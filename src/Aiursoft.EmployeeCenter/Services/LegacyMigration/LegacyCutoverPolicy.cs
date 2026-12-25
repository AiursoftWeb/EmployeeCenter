using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.LegacyMigration;

public class LegacyCutoverPolicy(
    GlobalSettingsService settings,
    EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public Task<bool> IsMigrationEnabledAsync() => settings.GetBoolSettingAsync(SettingsMap.LegacyFinanceMigrationEnabled);

    public async Task<bool> IsFinalizedAsync(LegacyMigrationSourceKind source, CancellationToken cancellationToken = default) =>
        await dbContext.LegacyCutoverMarkers.AsNoTracking().AnyAsync(marker =>
            marker.SourceKind == source && marker.Status == LegacyCutoverStatus.Finalized, cancellationToken);

    public async Task<bool> AreWritesEnabledAsync(LegacyMigrationSourceKind source)
    {
        if (await IsFinalizedAsync(source)) return false;
        return source switch
        {
            LegacyMigrationSourceKind.Reimbursement => await settings.GetBoolSettingAsync(SettingsMap.LegacyReimbursementWritesEnabled),
            LegacyMigrationSourceKind.CollectionRecord => await settings.GetBoolSettingAsync(SettingsMap.LegacyCollectionWritesEnabled),
            _ => true
        };
    }

    public async Task RequireApplyFreezeAsync(LegacyMigrationSourceKind source)
    {
        if (!await IsMigrationEnabledAsync())
            throw new InvalidOperationException("Legacy finance migration is disabled.");
        if (await AreWritesEnabledAsync(source))
            throw new InvalidOperationException("Legacy source writes must be disabled before apply.");
    }

    public async Task ValidateFinalizationConfigurationAsync(LegacyMigrationSourceKind source)
    {
        var key = WriteSetting(source);
        if (await settings.GetBoolSettingAsync(key))
            throw new InvalidOperationException($"The effective {source} write setting must be false before finalization.");
    }

    public async Task FinalizeAsync(LegacyMigrationSourceKind source, User actor, string version,
        CancellationToken cancellationToken = default)
    {
        await ValidateFinalizationConfigurationAsync(source);
        if (await IsFinalizedAsync(source, cancellationToken)) return;
        dbContext.LegacyCutoverMarkers.Add(new LegacyCutoverMarker
        {
            SourceKind = source,
            Status = LegacyCutoverStatus.Finalized,
            FinalizedAt = DateTime.UtcNow,
            FinalizedById = actor.Id,
            FinalizedByDisplayName = actor.DisplayName,
            FinalizationVersion = version
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string WriteSetting(LegacyMigrationSourceKind source) => source switch
    {
        LegacyMigrationSourceKind.Reimbursement => SettingsMap.LegacyReimbursementWritesEnabled,
        LegacyMigrationSourceKind.CollectionRecord => SettingsMap.LegacyCollectionWritesEnabled,
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };
}
