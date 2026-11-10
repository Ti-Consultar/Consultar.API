using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace _2___Application._1_Services.Integrations.Vp6;

public static class Vp6Registration
{
    // Only the MRP host uses plan integration settings; Auth also uses the shared application DI.
    public static IServiceCollection AddAccountPlanVp6Integration(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddVp6(configuration);
        services.AddScoped<_4_InfraData._1_Repositories.AccountPlanVp6IntegrationRepository>();
        services.AddScoped<AccountPlanVp6IntegrationService>();
        services.AddScoped<Vp6DreStructureService>();
        services.AddScoped<Vp6DreMappingService>();
        services.TryAddScoped<_4_InfraData._1_Repositories.AccountPlanAccessRepository>();
        return services;
    }

    public static IServiceCollection AddVp6(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<Vp6Options>(configuration.GetSection("Vp6"));
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(Vp6Transport.ClientName, (provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<Vp6Options>>().Value;
            client.BaseAddress = options.GetBaseUri();
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        })
        // Redirects must never forward a bearer token to an unvalidated destination.
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        .RemoveAllLoggers();
        services.AddSingleton<Vp6Transport>();
        services.AddSingleton<Vp6TokenCoordinator>();
        services.AddTransient<IVp6Client, Vp6Client>();
        services.AddHostedService<Vp6RenewalService>();
        return services;
    }
}

public sealed class Vp6RenewalService(Vp6TokenCoordinator tokens, TimeProvider clock, ILogger<Vp6RenewalService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Sequential polling; coordinator enforces the configured failure cooldown.
                await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken);
                await tokens.RenewStartedSessionAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Vp6Exception ex)
            {
                logger.LogWarning("Renovação VP6 indisponível: {Error}.", ex.Error);
                try { await Task.Delay(TimeSpan.FromSeconds(15), clock, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }
}
