using Aiursoft.CSTools.Tools;
using Aiursoft.DbTools.Switchable;
using Aiursoft.Scanner;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.WebTools.Abstractions.Models;
using Aiursoft.EmployeeCenter.InMemory;
using Aiursoft.EmployeeCenter.MySql;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Sqlite;
using Aiursoft.UiStack;
using Aiursoft.UiStack.Layout;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Mvc.Razor;
using Aiursoft.ClickhouseLoggerProvider;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Aiursoft.Canon.TaskQueue;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Canon.ScheduledTasks;
using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Mvc.DataAnnotations;
using Aiursoft.EmployeeCenter.Localization;

namespace Aiursoft.EmployeeCenter;

public class Startup : IWebStartup
{
    public void ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
    {
        // AppSettings.
        services.Configure<AppSettings>(configuration.GetSection("AppSettings"));
        services.Configure<OcrSettings>(configuration.GetSection("AppSettings:OCR"));
        services.Configure<AsrSettings>(configuration.GetSection("AppSettings:ASR"));

        // Validate OCR configuration (Skip in unit tests to avoid failing all tests)
        var ocrSettings = configuration.GetSection("AppSettings:OCR").Get<OcrSettings>();
        if (!EntryExtends.IsInUnitTests() && ocrSettings is { Enabled: true } && (string.IsNullOrEmpty(ocrSettings.Endpoint) || string.IsNullOrEmpty(ocrSettings.BearerToken)))
        {
            throw new InvalidOperationException("OCR is enabled but Endpoint or BearerToken is not configured in AppSettings:OCR. Please configure them or set Enabled to false.");
        }

        var asrSettings = configuration.GetSection("AppSettings:ASR").Get<AsrSettings>();
        if (!EntryExtends.IsInUnitTests() &&
            asrSettings is { Enabled: true } &&
            (string.IsNullOrEmpty(asrSettings.Endpoint) ||
             string.IsNullOrEmpty(asrSettings.BearerToken)))
        {
            throw new InvalidOperationException("ASR is enabled but Endpoint or BearerToken is not configured in AppSettings:ASR. Please configure them or set Enabled to false.");
        }
        if (!EntryExtends.IsInUnitTests() && asrSettings is { Enabled: true })
        {
            asrSettings.ValidateSegmentation();
        }

        // Relational database
        var (connectionString, dbType, allowCache) = configuration.GetDbSettings();
        services.AddSwitchableRelationalDatabase(
            dbType: EntryExtends.IsInUnitTests() ? "InMemory" : dbType,
            connectionString: connectionString,
            supportedDbs:
            [
                new MySqlSupportedDb(allowCache: allowCache, splitQuery: false),
                new SqliteSupportedDb(allowCache: allowCache, splitQuery: true),
                new InMemorySupportedDb()
            ]);

        services.AddLogging(builder =>
        {
            builder.AddClickhouse(options => configuration.GetSection("Logging:Clickhouse").Bind(options));
        });

        // Authentication and Authorization
        services.AddEmployeeCenterAuth(configuration);

        // Services
        services.AddMemoryCache();
        services.AddSingleton<Services.DnsAudit.DnsAuditSnapshotCache>();
        services.AddHealthChecks()
            .AddDbContextCheck<Entities.EmployeeCenterDbContext>();

        // Leave Management Services
        services.AddScoped<Services.HolidayService>();
        services.AddScoped<Services.LeaveBalanceService>();

        // Ledger Services
        services.AddScoped<Services.LedgerExchangeRateService>();
        services.AddScoped<Services.Currencies.CurrencyService>();
        services.AddScoped<Services.Currencies.ExchangeRateService>();
        services.AddScoped<Services.LedgerBalanceService>();
        services.AddScoped<Services.LedgerStatisticsService>();

        // Background Jobs (handled by scheduled task engine below)
        services.AddAssemblyDependencies(typeof(Startup).Assembly);

        // Must be registered AFTER AddAssemblyDependencies so the typed HttpClient registration
        // overrides the plain transient registration from ITransientDependency scanning.
        services.AddHttpClient<Services.OcrService>(client =>
        {
            var ocrConfig = configuration.GetSection("AppSettings:OCR").Get<OcrSettings>();
            client.Timeout = TimeSpan.FromSeconds(ocrConfig?.TimeoutSeconds ?? 1800);
        });
        services.AddHttpClient<Services.AsrService>(client =>
        {
            var asrConfig = configuration.GetSection("AppSettings:ASR").Get<AsrSettings>() ?? new AsrSettings();
            client.Timeout = asrConfig.GetProcessingTimeout();
        });
        services.AddHttpClient<Services.MeetingMinutesService>(client =>
        {
            var agentConfig = configuration.GetSection("AppSettings:Agent").Get<AgentSettings>();
            client.Timeout = TimeSpan.FromSeconds(agentConfig?.MeetingMinutesTimeoutSeconds ?? 600);
        });
        services.AddHttpClient("PublicDnsResolver", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Aiursoft-EmployeeCenter-PublicDnsResolver/1.0");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false
        });
        services.AddSingleton<Services.DnsAudit.PublicDnsResolver>();
        services.AddHttpClient("DnsAliasAudit")
            .ConfigurePrimaryHttpMessageHandler(serviceProvider => CreatePublicAuditHandler(serviceProvider));
        services.AddHttpClient("ServiceAvailabilityAudit")
            .ConfigurePrimaryHttpMessageHandler(serviceProvider => CreatePublicAuditHandler(serviceProvider));
        services.AddSingleton<NavigationState<Startup>>();

        // Background job queue
        services.AddTaskQueueEngine();
        services.AddScheduledTaskEngine();
        services.RegisterBackgroundJob<Services.BackgroundJobs.DummyJob>();
        var orphanAvatarCleanupJob = services.RegisterBackgroundJob<Services.BackgroundJobs.OrphanAvatarCleanupJob>();
        services.RegisterScheduledTask(registration: orphanAvatarCleanupJob, period: TimeSpan.FromHours(6), startDelay: TimeSpan.FromMinutes(5));
        var annualLeaveJob = services.RegisterBackgroundJob<Services.BackgroundJobs.AnnualLeaveAllocationJob>();
        services.RegisterScheduledTask(registration: annualLeaveJob, period: TimeSpan.FromHours(8), startDelay: TimeSpan.FromSeconds(25));
        
        var contractOcrJob = services.RegisterBackgroundJob<Services.BackgroundJobs.ContractOcrJob>();
        services.RegisterScheduledTask(registration: contractOcrJob, period: TimeSpan.FromHours(12), startDelay: TimeSpan.FromMinutes(15));

        var transactionOcrJob = services.RegisterBackgroundJob<Services.BackgroundJobs.TransactionOcrJob>();
        services.RegisterScheduledTask(registration: transactionOcrJob, period: TimeSpan.FromHours(12), startDelay: TimeSpan.FromMinutes(20));

        var documentProcessingJob = services.RegisterBackgroundJob<Services.BackgroundJobs.DocumentProcessingJobRunner>();
        services.RegisterScheduledTask(
            registration: documentProcessingJob,
            period: TimeSpan.FromMinutes(2),
            startDelay: EntryExtends.IsInUnitTests() ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(1));

        var audioAsrJob = services.RegisterBackgroundJob<Services.BackgroundJobs.AudioAsrJob>();
        services.RegisterScheduledTask(registration: audioAsrJob, period: TimeSpan.FromHours(12), startDelay: TimeSpan.FromMinutes(25));

        var audioMediaJob = services.RegisterBackgroundJob<Services.BackgroundJobs.AudioMediaJob>();
        services.RegisterScheduledTask(registration: audioMediaJob, period: TimeSpan.FromMinutes(5), startDelay: TimeSpan.FromMinutes(1));

        var audioFileCleanupJob = services.RegisterBackgroundJob<Services.BackgroundJobs.AudioFileCleanupJob>();
        services.RegisterScheduledTask(registration: audioFileCleanupJob, period: TimeSpan.FromMinutes(5), startDelay: TimeSpan.FromMinutes(2));

        var meetingMinutesJob = services.RegisterBackgroundJob<Services.BackgroundJobs.MeetingMinutesJob>();
        services.RegisterScheduledTask(registration: meetingMinutesJob, period: TimeSpan.FromMinutes(15), startDelay: TimeSpan.FromMinutes(30));

        var exportJob = services.RegisterBackgroundJob<Services.BackgroundJobs.ExportJob>();
        services.RegisterScheduledTask(registration: exportJob, period: TimeSpan.FromMinutes(15), startDelay: TimeSpan.FromSeconds(35));

        var dnsAuditJob = services.RegisterBackgroundJob<Services.BackgroundJobs.DnsAuditJob>();
        services.RegisterScheduledTask(
            registration: dnsAuditJob,
            period: TimeSpan.FromHours(3),
            startDelay: EntryExtends.IsInUnitTests() ? TimeSpan.FromDays(1) : TimeSpan.Zero);

        services.AddHttpClient();

        // Add the markdown pipeline and HTML sanitizer
        var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
        services.AddSingleton(pipeline);
        services.AddSingleton(_ =>
        {
            var sanitizer = new HtmlSanitizer();
            sanitizer.AllowedTags.Add("br");
            sanitizer.AllowedAttributes.Add("class");
            return sanitizer;
        });

        // Decimal RangeAttribute limits in the models are invariant schema values, not localized user text.
        services.AddSingleton<IValidationAttributeAdapterProvider, Services.InvariantRangeValidationAttributeAdapterProvider>();

        // Controllers and localization
        services.AddScoped<FinanceUiLocalizer>();
        services.AddControllersWithViews(options => options.Filters.Add<FinancePageTitleFilter>())
            .AddNewtonsoftJson(options =>
            {
                options.SerializerSettings.DateTimeZoneHandling = DateTimeZoneHandling.Utc;
                options.SerializerSettings.ContractResolver = new DefaultContractResolver();
            })
            .AddApplicationPart(typeof(Startup).Assembly)
            .AddApplicationPart(typeof(UiStackLayoutViewModel).Assembly)
            .AddViewLocalization(LanguageViewLocationExpanderFormat.Suffix)
            .AddDataAnnotationsLocalization();
    }

    private static SocketsHttpHandler CreatePublicAuditHandler(IServiceProvider serviceProvider)
    {
        var resolver = serviceProvider.GetRequiredService<Services.DnsAudit.PublicDnsResolver>();
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = resolver.ConnectAsync
        };
    }

    public void Configure(WebApplication app)
    {
        app.UseExceptionHandler("/Error/Code500");
        app.UseStatusCodePagesWithReExecute("/Error/Code{0}");
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/artifacts", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next();
        });
        app.UseUIStack();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        // Keep the hub action explicit, including when navigation uses Url.Action.
        app.MapControllerRoute("CompanyContactHub", "CompanyEntity/Index",
            new { controller = "CompanyEntity", action = "Index" });
        app.MapDefaultControllerRoute();
        app.MapHealthChecks("/health");
    }
}
