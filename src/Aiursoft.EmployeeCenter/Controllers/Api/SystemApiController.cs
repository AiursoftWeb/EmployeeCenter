using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/system")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class SystemApiController(
    EmployeeCenterDbContext dbContext,
    IHostEnvironment hostEnvironment,
    ILogger<SystemApiController> logger) : ControllerBase
{
    [HttpGet("info")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanViewSystemContext)]
    public async Task<IActionResult> Info()
    {
        var tableCounts = await GetTableCountsAsync();
        var (applied, defined, pending) = await GetMigrationInfoAsync();

        var process = Process.GetCurrentProcess();
        var startTimeUtc = process.StartTime.ToUniversalTime();
        var nowUtc = DateTime.UtcNow;

        return this.Protocol(new SystemInfoResponse
        {
            Code = Code.ResultShown,
            Message = "System info retrieved.",
            Runtime = new SystemRuntimeInfoDto
            {
                OsDescription = RuntimeInformation.OSDescription,
                Is64BitOperatingSystem = Environment.Is64BitOperatingSystem,
                MachineName = Environment.MachineName,
                DotNetVersion = RuntimeInformation.FrameworkDescription,
                ProcessId = Environment.ProcessId,
                ProcessName = process.ProcessName,
                Is64BitProcess = Environment.Is64BitProcess,
                ProcessStartTimeUtc = startTimeUtc,
                ServerTimeUtc = nowUtc,
                UptimeSeconds = Math.Max(0, (nowUtc - startTimeUtc).TotalSeconds),
                WorkingSetMb = Math.Round(process.WorkingSet64 / 1024.0 / 1024.0, 2),
                GcTotalMemoryMb = Math.Round(GC.GetTotalMemory(false) / 1024.0 / 1024.0, 2),
                IsInContainer = string.Equals(
                    Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"),
                    "true",
                    StringComparison.OrdinalIgnoreCase),
                OsArchitecture = RuntimeInformation.OSArchitecture.ToString(),
                ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                ProcessorCount = Environment.ProcessorCount,
                GcMode = GCSettings.IsServerGC ? "Server" : "Workstation",
                ThreadCount = process.Threads.Count,
                EnvironmentName = hostEnvironment.EnvironmentName
            },
            TableCounts = tableCounts,
            TotalDefinedMigrations = defined,
            AppliedMigrations = applied,
            PendingMigrations = pending
        });
    }

    [HttpPost("shutdown")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanRebootThisApp)]
    public IActionResult Shutdown([FromServices] IHostApplicationLifetime appLifetime)
    {
        logger.LogWarning("Application shutdown was requested via API by user: '{UserName}'", User.Identity?.Name);
        appLifetime.StopApplication();
        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = "Application shutdown initiated."
        });
    }

    private async Task<Dictionary<string, long>> GetTableCountsAsync()
    {
        var tableCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        var visitedNames = new HashSet<string>(StringComparer.Ordinal);
        var longCountAsync = typeof(EntityFrameworkQueryableExtensions)
            .GetMethods(BindingFlags.Static | BindingFlags.Public)
            .First(m => m.Name == nameof(EntityFrameworkQueryableExtensions.LongCountAsync)
                        && m.GetParameters().Length == 2);

        for (var type = dbContext.GetType(); type != null && type != typeof(object); type = type.BaseType)
        {
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!visitedNames.Add(prop.Name)) continue;
                if (!prop.PropertyType.IsGenericType) continue;
                if (prop.PropertyType.GetGenericTypeDefinition() != typeof(DbSet<>)) continue;

                var entityType = prop.PropertyType.GetGenericArguments()[0];
                if (dbContext.Model.FindEntityType(entityType) == null) continue;

                var dbSet = prop.GetValue(dbContext);
                if (dbSet == null) continue;

                try
                {
                    var count = await (Task<long>)longCountAsync
                        .MakeGenericMethod(entityType)
                        .Invoke(null, [dbSet, CancellationToken.None])!;
                    tableCounts[prop.Name] = count;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to count rows for DbSet property '{PropertyName}'", prop.Name);
                }
            }
        }

        return tableCounts;
    }

    private async Task<(List<MigrationEntryDto> Applied, int Defined, List<string> Pending)> GetMigrationInfoAsync()
    {
        try
        {
            var appliedIds = (await dbContext.Database.GetAppliedMigrationsAsync())
                .Select(id =>
                {
                    var entry = new Models.SystemViewModels.MigrationEntry { Id = id };
                    return new MigrationEntryDto
                    {
                        Id = entry.Id,
                        Name = entry.Name,
                        AppliedAtUtc = entry.AppliedAt
                    };
                })
                .ToList();
            var definedCount = dbContext.Database.GetMigrations().Count();
            var pendingList = (await dbContext.Database.GetPendingMigrationsAsync()).ToList();
            return (appliedIds, definedCount, pendingList);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to retrieve migration information");
            return ([], 0, []);
        }
    }
}
