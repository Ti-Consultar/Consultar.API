using _2___Application._1_Services.Integrations.Vp6;
using _2___Application._4__DependencyInjectionConfig;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ConsultarMRP.Tests.Integrations;

public sealed class Vp6RegistrationTests
{
    [Fact]
    public void Shared_registration_used_by_auth_does_not_require_vp6()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = "test-only-signing-key-with-32-characters",
            ["Jwt:Issuer"] = "test", ["Jwt:Audience"] = "test"
        }).Build();
        DependencyInjectionConfig.Configure(services, configuration, "Server=(local);Database=Unused;Integrated Security=True");
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(AccountPlanVp6IntegrationService));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(AccountPlanVp6IntegrationRepository));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IVp6Client));
    }

    [Fact]
    public void Mrp_module_resolves_configuration_service_and_all_vp6_dependencies_without_credentials()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CoreServiceDbContext>(options => options.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddScoped<CompanyRepository>();
        services.AddAccountPlanVp6Integration(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<AccountPlanVp6IntegrationService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IVp6Client>());
        Assert.Same(provider.GetRequiredService<Vp6TokenCoordinator>(), scope.ServiceProvider.GetRequiredService<Vp6TokenCoordinator>());
    }
}
