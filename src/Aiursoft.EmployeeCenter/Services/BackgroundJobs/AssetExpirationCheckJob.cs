using Aiursoft.Canon.BackgroundJobs;

namespace Aiursoft.EmployeeCenter.Services.BackgroundJobs;

public sealed class AssetExpirationCheckJob(AssetExpirationAlertSyncService syncService) : IBackgroundJob
{
    public string Name => "Asset & Credential Expiration Check";
    public string Description => "Checks intangible assets and shared passwords for upcoming or passed expiration dates and synchronizes alerts with AlertCenter.";

    public async Task ExecuteAsync()
    {
        await syncService.SynchronizeAsync();
    }
}
