using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using _2___Application._1_Services.Integrations.Vp6;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ConsultarMRP.Tests.Integrations;

public sealed class Vp6ClientTests
{
    [Fact]
    public async Task Dre_serializes_all_branches_as_repeated_query_parameters()
    {
        using var f = new Fixture();
        f.OnGet = _ => Fixture.Json(new { meses = Array.Empty<string>(), linhas = Array.Empty<object>() });
        await f.Client.GetDreAsync("alpha", new Vp6DreQuery(2, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 1), "contabil", true)
            { Filiais = new long[] { 4, 1, 3, 5, 2 } });
        var request = Assert.Single(f.Requests, x => x.Method == "GET");
        Assert.Equal("alpha", request.Schema);
        Assert.Equal("?versao=2&data_inicio=2026-01-01&data_fim=2026-12-01&visao=contabil&incluir_contas=1&filial=4&filial=1&filial=3&filial=5&filial=2", request.Uri.Query);
    }

    [Fact]
    public async Task Dre_rejects_conflicting_or_invalid_branch_filters_before_http()
    {
        using var f = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Client.GetDreAsync("alpha",
            new Vp6DreQuery(1, null, null, "contabil", false) { Filial = 1, Filiais = new long[] { 2 } }));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Client.GetDreAsync("alpha",
            new Vp6DreQuery(1, null, null, "contabil", false) { Filiais = new long[] { 0 } }));
        Assert.Empty(f.Requests);
    }

    [Fact]
    public async Task Structure_query_omits_dates_and_uses_existing_tenant_and_branch_contract()
    {
        using var f = new Fixture();
        f.OnGet = _ => Fixture.Json(new { meses = Array.Empty<string>(), linhas = Array.Empty<object>() });
        await f.Client.GetDreAsync("alpha", new Vp6DreQuery(1, null, null, "contabil", false) { Filial = 4 });
        var request = Assert.Single(f.Requests, x => x.Method == "GET");
        Assert.Equal("alpha", request.Schema);
        Assert.Equal("/api/dre/painel/", request.Uri.AbsolutePath);
        Assert.Equal("?versao=1&visao=contabil&incluir_contas=0&filial=4", request.Uri.Query);
    }

    [Fact]
    public async Task Branch_page_preserves_envelope_fields_and_does_not_fetch_next()
    {
        using var f = new Fixture();
        f.OnGet = _ => Fixture.Json(new { count = 6, next = "?page=3&page_size=1", previous = "?page=1&page_size=1", total_pages = 6,
            results = new[] { new { id = 4, nome = "FILIAL", codigo = "2", marca = "JEEP", nome_dealernet = "", ativo_integracao = true, label = "2 - FILIAL" } } });
        var result = await f.Client.GetBranchesPageAsync("alpha", 2, 1);
        var request = Assert.Single(f.Requests, x => x.Method == "GET");
        Assert.Equal("/api/planejamento/filial/", request.Uri.AbsolutePath);
        Assert.Equal("?page=2&page_size=1", request.Uri.Query);
        Assert.Equal("alpha", request.Schema);
        Assert.Equal(6, result.Count);
        Assert.Equal(6, result.TotalPages);
        Assert.Equal("?page=3&page_size=1", result.Next);
        Assert.Equal("?page=1&page_size=1", result.Previous);
        var branch = Assert.Single(result.Results);
        Assert.Equal(4, branch.Id);
        Assert.Equal("", branch.NomeDealernet);
        Assert.True(branch.AtivoIntegracao);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(6, json.RootElement.GetProperty("total_pages").GetInt32());
        Assert.True(json.RootElement.GetProperty("results")[0].GetProperty("ativo_integracao").GetBoolean());
        Assert.Equal("", json.RootElement.GetProperty("results")[0].GetProperty("nome_dealernet").GetString());
    }

    [Theory]
    [InlineData("https://external.test/api/planejamento/filial/?page=2")]
    [InlineData("/api/login/")]
    public async Task Branch_page_rejects_unsafe_links(string next)
    {
        using var f = new Fixture();
        f.OnGet = _ => Fixture.Json(new { count = 1, next, results = Array.Empty<object>() });
        Assert.Equal(Vp6Error.InvalidResponse, (await Assert.ThrowsAsync<Vp6Exception>(() =>
            f.Client.GetBranchesPageAsync("alpha"))).Error);
        Assert.Single(f.Requests, x => x.Method == "GET");
    }

    [Fact]
    public async Task First_access_logs_in_and_concurrent_calls_reuse_one_session()
    {
        using var fixture = new Fixture();
        await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => fixture.Client.GetOrganizationsAsync()));
        Assert.Equal(1, fixture.Logins);
        Assert.Equal(0, fixture.Refreshes);
        Assert.All(fixture.Requests.Where(x => x.Method == "GET"), r =>
        {
            Assert.Null(r.Schema);
            Assert.Equal(fixture.Access, r.Bearer);
            Assert.StartsWith("https://vp6.test/api/", r.Uri.AbsoluteUri);
        });
        var login = Assert.Single(fixture.Requests, x => x.Method == "POST");
        Assert.Contains("multipart/form-data", login.ContentType);
        Assert.Contains("email", login.Body);
        Assert.Contains("password", login.Body);
    }

    [Fact]
    public async Task Proactive_refresh_is_serialized_and_preserves_refresh_without_rotation()
    {
        using var fixture = new Fixture();
        await fixture.Client.GetOrganizationsAsync();
        fixture.Clock.Advance(1750);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fixture.Client.GetOrganizationsAsync()));
        Assert.Equal(1, fixture.Refreshes);
        fixture.Clock.Advance(1750);
        await fixture.Client.GetOrganizationsAsync();
        Assert.Equal(2, fixture.Refreshes);
        Assert.All(fixture.Requests.Where(x => x.Uri.AbsolutePath.EndsWith("refresh/")),
            r => Assert.Contains(fixture.Refresh, r.Body));
    }

    [Fact]
    public async Task Rotated_refresh_is_used_next_time()
    {
        using var fixture = new Fixture();
        var rotated = fixture.Jwt(80000);
        fixture.OnRefresh = _ => Fixture.Json(new { access = fixture.Jwt(1800), refresh = rotated, expires_in = 1800 });
        await fixture.Client.GetOrganizationsAsync();
        fixture.Clock.Advance(1750);
        await fixture.Client.GetOrganizationsAsync();
        fixture.Clock.Advance(1750);
        await fixture.Client.GetOrganizationsAsync();
        Assert.Contains(rotated, fixture.Requests.Last(x => x.Uri.AbsolutePath.EndsWith("refresh/")).Body);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    public async Task Explicit_refresh_rejection_logs_in_once(int status)
    {
        using var fixture = new Fixture();
        await fixture.Client.GetOrganizationsAsync();
        fixture.OnRefresh = _ => Fixture.Json(new { code = "token_not_valid" }, status);
        fixture.Clock.Advance(1750);
        await fixture.Client.GetOrganizationsAsync();
        Assert.Equal(2, fixture.Logins);
        Assert.Equal(1, fixture.Refreshes);
    }

    [Fact]
    public async Task Expired_refresh_goes_directly_to_login()
    {
        using var fixture = new Fixture();
        await fixture.Client.GetOrganizationsAsync();
        fixture.Clock.Advance(90000);
        await fixture.Client.GetOrganizationsAsync();
        Assert.Equal(2, fixture.Logins);
        Assert.Equal(0, fixture.Refreshes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unauthorized_replays_at_most_once(bool alwaysUnauthorized)
    {
        using var fixture = new Fixture();
        var gets = 0;
        fixture.OnGet = _ => ++gets == 1 || alwaysUnauthorized
            ? Fixture.Json(new { }, 401) : Fixture.Json(Array.Empty<object>());
        if (alwaysUnauthorized)
            Assert.Equal(Vp6Error.Authentication, (await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync())).Error);
        else await fixture.Client.GetOrganizationsAsync();
        Assert.Equal(2, gets);
        Assert.Equal(1, fixture.Refreshes);
        Assert.Equal(1, fixture.Logins);
    }

    [Fact]
    public async Task Concurrent_unauthorized_responses_reuse_replacement_token()
    {
        using var fixture = new Fixture();
        await fixture.Client.GetOrganizationsAsync();
        var old = fixture.Access;
        fixture.OnGet = request => request.Bearer == old ? Fixture.Json(new { }, 401) : Fixture.Json(Array.Empty<object>());
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fixture.Client.GetOrganizationsAsync()));
        Assert.Equal(1, fixture.Refreshes);
    }

    [Fact]
    public async Task Forbidden_does_not_refresh()
    {
        using var fixture = new Fixture();
        fixture.OnGet = _ => Fixture.Json(new { }, 403);
        Assert.Equal(Vp6Error.Authorization, (await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync())).Error);
        Assert.Equal(0, fixture.Refreshes);
    }

    [Fact]
    public async Task Concurrent_schemas_remain_per_request_and_blank_schema_is_rejected()
    {
        using var fixture = new Fixture();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => fixture.Client.GetVersionsAsync("schema_" + i)));
        Assert.Equal(20, fixture.Requests.Where(x => x.Method == "GET").Select(x => x.Schema).Distinct().Count());
        Assert.All(fixture.Requests.Where(x => x.Method == "GET"), request =>
        {
            Assert.Equal("/api/planejamento/versao/", request.Uri.AbsolutePath);
            Assert.Equal(string.Empty, request.Uri.Query);
        });
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Client.GetVersionsAsync(" "));
        Assert.DoesNotContain(fixture.Requests, r => r.Schema == "public");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pagination_collects_all_results(bool costCenters)
    {
        using var fixture = new Fixture();
        fixture.OnGet = r => r.Uri.Query.Contains("page=1&")
            ? Fixture.Json(new { count = 2, next = "?page=2&page_size=1000", results = new[] { new { id = 1, codigo = "01" } } })
            : Fixture.Json(new { count = 2, next = (string?)null, results = new[] { new { id = 2, codigo = "02" } } });
        if (costCenters) Assert.Equal(2, (await fixture.Client.GetCostCentersAsync("company")).Count);
        else Assert.Equal(2, (await fixture.Client.GetBranchesAsync("company")).Count);
        var requests = fixture.Requests.Where(x => x.Method == "GET").ToArray();
        Assert.Equal(2, requests.Length);
        Assert.All(requests, request =>
        {
            Assert.Equal(costCenters ? "/api/planejamento/centro-custo/" : "/api/planejamento/filial/", request.Uri.AbsolutePath);
            Assert.Equal("company", request.Schema);
        });
        Assert.Contains(requests, request => request.Uri.Query == "?page=1&page_size=1000");
        Assert.Contains(requests, request => request.Uri.Query == "?page=2&page_size=1000");
    }

    [Theory]
    [InlineData("https://evil.test/api/planejamento/filial/?page=2")]
    [InlineData("https://vp6.test/outside?page=2")]
    [InlineData("https://vp6.test/api/login/")]
    [InlineData("?page=1&page_size=1000")]
    [InlineData("https://user@vp6.test/api/planejamento/filial/?page=2")]
    public async Task Unsafe_or_cyclic_next_is_rejected_before_request(string next)
    {
        using var fixture = new Fixture();
        fixture.OnGet = _ => Fixture.Json(new { count = 2, next, results = new[] { new { id = 1 } } });
        Assert.Equal(Vp6Error.InvalidResponse, (await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetBranchesAsync("company"))).Error);
        Assert.Single(fixture.Requests, x => x.Method == "GET");
    }

    [Fact]
    public async Task Dre_preserves_decimal_values_numeric_children_and_encodes_query()
    {
        using var fixture = new Fixture();
        fixture.OnGet = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"meses":["2026-01"],"incluir_ano_anterior":false,"linhas":[
                  {"tipo":"GRUPO","children":[{"tipo":"SUBGRUPO","children":[
                    {"tipo":"CONTA","codigo":"3.1","2026-01_plan":1234567890.123456789,"total_real":null}]}]},
                  {"tipo":"AGREGADOR","children":[9,10]},
                  {"tipo":"NAO_MAPEADO"},{"tipo":"CONTA_INEXISTENTE"}]}
                """, Encoding.UTF8, "application/json")
        };
        var result = await fixture.Client.GetDreAsync("company", new Vp6DreQuery(1,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 28), "valor & outro", true));
        var subgroup = Vp6DreLine.ReadChild(Assert.Single(result.Linhas[0].Children!));
        var account = Vp6DreLine.ReadChild(Assert.Single(subgroup.Children!));
        Assert.Equal(1234567890.123456789m, account.GetFinancialValue("2026-01_plan"));
        Assert.Null(account.GetFinancialValue("total_real"));
        Assert.Equal(9, result.Linhas[1].Children![0].GetInt64());
        var uri = fixture.Requests.Last().Uri.AbsoluteUri;
        Assert.Contains("visao=valor%20%26%20outro", uri);
        Assert.Contains("data_inicio=2026-01-01", uri);
        Assert.Contains("incluir_contas=1", uri);
        Assert.DoesNotContain("filial=", uri);
    }

    [Fact]
    public async Task Transient_refresh_failure_uses_unexpired_access_with_cooldown_but_never_expired_access()
    {
        using var fixture = new Fixture();
        await fixture.Client.GetOrganizationsAsync();
        fixture.OnRefresh = _ => Fixture.Json(new { }, 503);
        fixture.Clock.Advance(1750);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fixture.Client.GetOrganizationsAsync()));
        Assert.Equal(1, fixture.Refreshes);
        Assert.Equal(1, fixture.Logins);
        fixture.Clock.Advance(51);
        var before = fixture.Requests.Count(x => x.Method == "GET");
        Assert.Equal(Vp6Error.Unavailable, (await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync())).Error);
        Assert.Equal(before, fixture.Requests.Count(x => x.Method == "GET"));
        Assert.Equal(1, fixture.Logins);
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated_without_authentication_retry()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.OnRefresh = _ => { cancellation.Cancel(); cancellation.Token.ThrowIfCancellationRequested(); return null!; };
        await fixture.Client.GetOrganizationsAsync();
        fixture.Clock.Advance(1750);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Client.GetOrganizationsAsync(cancellation.Token));
        Assert.Equal(1, fixture.Refreshes);
        Assert.Equal(1, fixture.Logins);
    }

    [Fact]
    public async Task Network_and_timeout_errors_are_sanitized_and_do_not_retry_posts()
    {
        using var fixture = new Fixture();
        fixture.OnLogin = _ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "secret-body");
        var error = await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync());
        Assert.Equal(Vp6Error.Unavailable, error.Error);
        Assert.Equal(HttpRequestError.NameResolutionError, error.TransportError);
        Assert.DoesNotContain("secret-body", error.ToString());
        var cachedError = await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync());
        Assert.Equal(HttpRequestError.NameResolutionError, cachedError.TransportError);
        Assert.Equal(1, fixture.Logins);
        fixture.Clock.Advance(16);
        fixture.OnLogin = _ => throw new TaskCanceledException();
        Assert.Equal(Vp6Error.Timeout, (await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync())).Error);
        Assert.Equal(2, fixture.Logins);
    }

    [Fact]
    public async Task Expires_in_is_used_when_access_has_no_exp()
    {
        using var fixture = new Fixture();
        fixture.OnLogin = _ => Fixture.Json(new { access = "opaque-access", refresh = fixture.Refresh, expires_in = 120 });
        await fixture.Client.GetOrganizationsAsync();
        fixture.Clock.Advance(61);
        await fixture.Client.GetOrganizationsAsync();
        Assert.Equal(1, fixture.Refreshes);
    }

    [Fact]
    public async Task Malformed_success_is_invalid_response()
    {
        using var fixture = new Fixture();
        fixture.OnGet = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not-json") };
        Assert.Equal(Vp6Error.InvalidResponse, (await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync())).Error);
    }

    [Fact]
    public async Task Registration_and_background_start_do_not_require_credentials_or_login()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddVp6(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        Assert.NotNull(provider.GetRequiredService<IVp6Client>());
        var service = Assert.Single(provider.GetServices<IHostedService>());
        await service.StartAsync(default);
        await service.StopAsync(default);
    }

    [Fact]
    public async Task Worker_renews_only_started_sessions_and_stops_cleanly()
    {
        using var fixture = new Fixture();
        using var worker = new Vp6RenewalService(fixture.Coordinator, fixture.Clock, NullLogger<Vp6RenewalService>.Instance);
        await worker.StartAsync(default);
        try
        {
            await Task.Delay(1100);
            Assert.Equal(0, fixture.Logins);
            await fixture.Client.GetOrganizationsAsync();
            var renewed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.OnRefresh = _ =>
            {
                renewed.TrySetResult();
                return Fixture.Json(new { access = fixture.Jwt(1800), expires_in = 1800 });
            };
            fixture.Clock.Advance(1750);
            await renewed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { await worker.StopAsync(default); }
        Assert.Equal(1, fixture.Refreshes);
        Assert.Equal(1, fixture.Logins);
    }

    [Fact]
    public async Task Missing_refresh_reauthenticates_and_bad_request_does_not_discard_refresh()
    {
        using var fixture = new Fixture();
        fixture.OnLogin = _ => Fixture.Json(new { access = fixture.Jwt(1800) });
        await fixture.Client.GetOrganizationsAsync();
        fixture.Clock.Advance(1750);
        await fixture.Client.GetOrganizationsAsync();
        Assert.Equal(2, fixture.Logins);
        Assert.Equal(0, fixture.Refreshes);

        using var other = new Fixture();
        await other.Client.GetOrganizationsAsync();
        other.OnRefresh = _ => Fixture.Json(new { code = "other_error" }, 400);
        other.Clock.Advance(1801);
        Assert.Equal(Vp6Error.RequestRejected, (await Assert.ThrowsAsync<Vp6Exception>(() => other.Client.GetOrganizationsAsync())).Error);
        Assert.Equal(1, other.Logins);
        other.Clock.Advance(16);
        other.OnRefresh = null;
        await other.Client.GetOrganizationsAsync();
        Assert.Equal(1, other.Logins);
        Assert.Equal(2, other.Refreshes);
    }

    [Fact]
    public async Task Rejected_access_cannot_be_fallback_on_refresh_failure()
    {
        using var fixture = new Fixture();
        fixture.OnGet = _ => Fixture.Json(new { }, 401);
        fixture.OnRefresh = _ => Fixture.Json(new { }, 503);
        Assert.Equal(Vp6Error.Unavailable, (await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync())).Error);
        await Assert.ThrowsAsync<Vp6Exception>(() => fixture.Client.GetOrganizationsAsync());
        Assert.Single(fixture.Requests, x => x.Method == "GET");
        Assert.Equal(1, fixture.Refreshes);
        Assert.Equal(1, fixture.Logins);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }

    private sealed record Request(string Method, Uri Uri, string? Bearer, string? Schema, string Body, string? ContentType);

    private sealed class Fixture : HttpMessageHandler, IHttpClientFactory
    {
        public Clock Clock { get; } = new();
        public ConcurrentQueue<Request> Requests { get; } = new();
        public Func<Request, HttpResponseMessage>? OnGet { get; set; }
        public Func<Request, HttpResponseMessage>? OnRefresh { get; set; }
        public Func<Request, HttpResponseMessage>? OnLogin { get; set; }
        public int Logins;
        public int Refreshes;
        public string Access = "";
        public string Refresh { get; }
        public IVp6Client Client { get; }
        private readonly Vp6TokenCoordinator coordinator;
        public Vp6TokenCoordinator Coordinator => coordinator;
        public Fixture()
        {
            Refresh = Jwt(86400);
            var options = Options.Create(new Vp6Options { BaseUrl = "https://vp6.test/api/", Email = "fake@example.test", Password = "fake-password" });
            var transport = new Vp6Transport(this);
            coordinator = new Vp6TokenCoordinator(transport, options, Clock);
            Client = new Vp6Client(transport, coordinator, options);
        }
        public string Jwt(int lifetime) => "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { exp = Clock.GetUtcNow().AddSeconds(lifetime).ToUnixTimeSeconds(), jti = Guid.NewGuid() })))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".fake";
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var captured = new Request(request.Method.Method, request.RequestUri!, request.Headers.Authorization?.Parameter,
                request.Headers.TryGetValues("x-tenant-domain", out var values) ? values.Single() : null,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct), request.Content?.Headers.ContentType?.ToString());
            Requests.Enqueue(captured);
            await Task.Yield();
            if (captured.Uri.AbsolutePath.EndsWith("login/"))
            {
                Interlocked.Increment(ref Logins);
                Access = Jwt(1800);
                return OnLogin?.Invoke(captured) ?? Json(new { access = Access, refresh = Refresh, tenant_schema = "public" });
            }
            if (captured.Uri.AbsolutePath.EndsWith("refresh/"))
            {
                Interlocked.Increment(ref Refreshes);
                Access = Jwt(1800);
                return OnRefresh?.Invoke(captured) ?? Json(new { access = Access, expires_in = 1800 });
            }
            return OnGet?.Invoke(captured) ?? Json(Array.Empty<object>());
        }
        public static HttpResponseMessage Json(object value, int status = 200) => new((HttpStatusCode)status)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
        protected override void Dispose(bool disposing)
        {
            if (disposing) coordinator.Dispose();
            base.Dispose(disposing);
        }
    }
}
