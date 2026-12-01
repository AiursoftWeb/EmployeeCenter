using Aiursoft.AiurProtocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Aiursoft.EmployeeCenter.SDK;

public static class Extensions
{
    public static IServiceCollection AddEmployeeCenterSdk(this IServiceCollection services, string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        services.AddAiurProtocolClient();
        services.Configure<EmployeeCenterApiOptions>(options => options.Endpoint = endpoint);
        services.TryAddScoped<IEmployeeCenterAccessTokenProvider, EmptyEmployeeCenterAccessTokenProvider>();
        services.AddScoped<EmployeeCenterApiClient>();
        return services;
    }
}
