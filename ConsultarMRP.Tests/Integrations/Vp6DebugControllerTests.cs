using System.Net;
using _2___Application._1_Services.Integrations.Vp6;
using ConsultarMRP.API.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Xunit;

namespace ConsultarMRP.Tests.Integrations;

public sealed class Vp6DebugControllerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Discovery_exposes_diagnostics_only_in_development(bool development)
    {
        var manager = new ApplicationPartManager();
        manager.ApplicationParts.Add(new AssemblyPart(typeof(Vp6DebugController).Assembly));
        manager.FeatureProviders.Add(new ControllerFeatureProvider());
        manager.FeatureProviders.Add(new Vp6DebugFeatureProvider(development));
        var feature = new ControllerFeature();
        manager.PopulateFeature(feature);
        Assert.Equal(development, feature.Controllers.Any(t => t.AsType() == typeof(Vp6DebugController)));
        Assert.Contains(feature.Controllers, t => t.AsType() == typeof(DreV2Controller));
        var authorization = Assert.Single(typeof(Vp6DebugController).GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>());
        Assert.Empty(typeof(Vp6DebugController).GetCustomAttributes(typeof(AllowAnonymousAttribute), true));
    }

    [Theory]
    [InlineData(Vp6Error.Authentication, 502)]
    [InlineData(Vp6Error.Authorization, 502)]
    [InlineData(Vp6Error.InvalidResponse, 502)]
    [InlineData(Vp6Error.Timeout, 504)]
    [InlineData(Vp6Error.Unavailable, 503)]
    [InlineData(Vp6Error.Configuration, 503)]
    public async Task Upstream_failures_return_safe_problem_details(Vp6Error error, int expectedStatus)
    {
        var controller = new Vp6DebugController(new StubClient(new Vp6Exception(error, HttpStatusCode.Unauthorized)));
        var result = Assert.IsType<ObjectResult>(await controller.Organizations(default));
        Assert.Equal(expectedStatus, result.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal(error.ToString(), problem.Extensions["vp6Error"]);
        Assert.Equal(401, problem.Extensions["vp6StatusCode"]);
    }

    [Fact]
    public async Task Transport_diagnostic_exposes_only_the_safe_category()
    {
        var controller = new Vp6DebugController(new StubClient(
            new Vp6Exception(Vp6Error.Unavailable, transportError: HttpRequestError.SecureConnectionError)));
        var result = Assert.IsType<ObjectResult>(await controller.Organizations(default));
        Assert.Equal(503, result.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal("SecureConnectionError", problem.Extensions["vp6TransportError"]);
        Assert.False(problem.Extensions.ContainsKey("vp6StatusCode"));
    }

    [Fact]
    public async Task Request_cancellation_is_not_converted_to_an_upstream_error()
    {
        var controller = new Vp6DebugController(new StubClient(new OperationCanceledException()));
        await Assert.ThrowsAsync<OperationCanceledException>(() => controller.Organizations(default));
    }

    private sealed class StubClient(Exception error) : IVp6Client
    {
        public Task<Vp6BranchPage> GetBranchesPageAsync(string schema, int page = 1, int pageSize = 1000, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6Organization>> GetOrganizationsAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<IReadOnlyList<Vp6Organization>>(error);
        public Task<IReadOnlyList<Vp6Version>> GetVersionsAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6Branch>> GetBranchesAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6CostCenter>> GetCostCentersAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Vp6DreResponse> GetDreAsync(string schema, Vp6DreQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
