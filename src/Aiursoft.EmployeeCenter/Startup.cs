using Aiursoft.AgentKit;
using Aiursoft.AgentKit.AgentRunner;
using Aiursoft.CSTools.Tools;
using Aiursoft.AiurProtocol;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.DbTools.Switchable;
using Aiursoft.Scanner;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.WebTools.Abstractions.Models;
using Aiursoft.EmployeeCenter.InMemory;
using Aiursoft.EmployeeCenter.MySql;
using Aiursoft.EmployeeCenter.Services.Agent;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Sqlite;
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
        services.AddScoped<Services.LedgerBalanceService>();
        services.AddScoped<Services.LedgerStatisticsService>();

        // In-process RBAC AI Assistant (Aiursoft.AgentKit.AgentRunner 10.1.0)
        services.AddSingleton(TimeProvider.System);
        services.AddHttpClient(OpenAiCompatibleAgentModelClient.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
        });
        services.AddScoped<OpenAiCompatibleAgentModelClient>();
        services.AddScoped<IAgentModelClient>(sp => sp.GetRequiredService<OpenAiCompatibleAgentModelClient>());
        services.AddScoped<IResumableAgentRunner>(sp => AgentRunnerFactory.CreateBounded(sp.GetRequiredService<IAgentModelClient>()));
        services.AddScoped<IAgentRunner>(sp => sp.GetRequiredService<IResumableAgentRunner>());
        services.AddScoped<EmployeeCenterAgentToolCatalog>();
        services.AddScoped<EmployeeCenterPageContextProvider>();
        services.AddScoped<EmployeeCenterAgentService>();
        services.AddSingleton<AgentRequestLimiter>();
        services.AddSingleton<EmployeeCenterConversationService>();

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
        services.AddHttpClient("DnsAliasAuditIPv4")
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
                CreatePublicAuditHandler(serviceProvider, System.Net.Sockets.AddressFamily.InterNetwork));
        services.AddHttpClient("DnsAliasAuditIPv6")
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
                CreatePublicAuditHandler(serviceProvider, System.Net.Sockets.AddressFamily.InterNetworkV6));
        services.AddHttpClient("ServiceAvailabilityAuditIPv4")
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
                CreatePublicAuditHandler(serviceProvider, System.Net.Sockets.AddressFamily.InterNetwork));
        services.AddHttpClient("ServiceAvailabilityAuditIPv6")
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
                CreatePublicAuditHandler(serviceProvider, System.Net.Sockets.AddressFamily.InterNetworkV6));
        services.AddSingleton<NavigationState<Startup>>();

        services.AddAiurProtocolClient();
        services.AddScoped<IAlertCenterSettingsProvider, AlertCenterSettingsProvider>();
        services.AddScoped<Services.DnsAudit.IAuditIncidentClient, Services.DnsAudit.AuditIncidentClient>();
        services.AddScoped<Services.DnsAudit.AuditIncidentSyncService>();
        services.AddScoped<Services.BackgroundJobs.ExportJobIncidentService>();

        // Background job queue
        services.AddTaskQueueEngine();
        services.AddScheduledTaskEngine();
        services.RegisterBackgroundJob<Services.BackgroundJobs.DummyJob>();
        var qualificationUploadCleanupJob = services.RegisterBackgroundJob<Services.BackgroundJobs.QualificationUploadCleanupJob>();
        services.RegisterScheduledTask(registration: qualificationUploadCleanupJob, period: TimeSpan.FromMinutes(10), startDelay: TimeSpan.FromMinutes(1));
        var orphanAvatarCleanupJob = services.RegisterBackgroundJob<Services.BackgroundJobs.OrphanAvatarCleanupJob>();
        services.RegisterScheduledTask(registration: orphanAvatarCleanupJob, period: TimeSpan.FromHours(6), startDelay: TimeSpan.FromMinutes(5));
        var annualLeaveJob = services.RegisterBackgroundJob<Services.BackgroundJobs.AnnualLeaveAllocationJob>();
        services.RegisterScheduledTask(registration: annualLeaveJob, period: TimeSpan.FromHours(8), startDelay: TimeSpan.FromSeconds(25));
        
        var contractOcrJob = services.RegisterBackgroundJob<Services.BackgroundJobs.ContractOcrJob>();
        services.RegisterScheduledTask(registration: contractOcrJob, period: TimeSpan.FromHours(12), startDelay: TimeSpan.FromMinutes(15));

        var transactionOcrJob = services.RegisterBackgroundJob<Services.BackgroundJobs.TransactionOcrJob>();
        services.RegisterScheduledTask(registration: transactionOcrJob, period: TimeSpan.FromHours(12), startDelay: TimeSpan.FromMinutes(20));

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

        services.RegisterBackgroundJob<Services.BackgroundJobs.DnsAuditJob>();
        // The lightweight scheduled job only runs the audit when its persisted result is due.
        var dnsAuditJob = services.RegisterBackgroundJob<Services.BackgroundJobs.ScheduledDnsAuditJob>();
        services.RegisterScheduledTask(
            registration: dnsAuditJob,
            period: TimeSpan.FromMinutes(1),
            startDelay: EntryExtends.IsInUnitTests() ? TimeSpan.FromDays(1) : TimeSpan.Zero,
            skipIfStacked: true);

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

        // Controllers and localization
        services.AddControllersWithViews()
            .AddAiurProtocol()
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

    private static SocketsHttpHandler CreatePublicAuditHandler(
        IServiceProvider serviceProvider,
        System.Net.Sockets.AddressFamily addressFamily = System.Net.Sockets.AddressFamily.Unspecified)
    {
        var resolver = serviceProvider.GetRequiredService<Services.DnsAudit.PublicDnsResolver>();
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseProxy = false,
            ConnectCallback = (context, token) => resolver.ConnectAsync(context, addressFamily, token)
        };
    }

    public void Configure(WebApplication app)
    {
        app.UseExceptionHandler("/Error/Code500");
        app.UseStatusCodePagesWithReExecute("/Error/Code{0}");
        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapDefaultControllerRoute();
        app.MapHealthChecks("/health");
    }
}
