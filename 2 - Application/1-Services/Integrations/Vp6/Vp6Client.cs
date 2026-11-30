using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Options;

namespace _2___Application._1_Services.Integrations.Vp6;

public interface IVp6Client
{
    Task<IReadOnlyList<Vp6Organization>> GetOrganizationsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Vp6Version>> GetVersionsAsync(string schema, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Vp6Branch>> GetBranchesAsync(string schema, CancellationToken cancellationToken = default);
    Task<Vp6BranchPage> GetBranchesPageAsync(string schema, int page = 1, int pageSize = 1000, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Vp6CostCenter>> GetCostCentersAsync(string schema, CancellationToken cancellationToken = default);
    Task<Vp6DreResponse> GetDreAsync(string schema, Vp6DreQuery query, CancellationToken cancellationToken = default);
}

public sealed class Vp6Client(Vp6Transport transport, Vp6TokenCoordinator tokens, IOptions<Vp6Options> options) : IVp6Client
{
    public async Task<IReadOnlyList<Vp6Organization>> GetOrganizationsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<Vp6Organization>>(Resolve("clients/org-list/"), null, cancellationToken);

    public async Task<IReadOnlyList<Vp6Version>> GetVersionsAsync(string schema, CancellationToken cancellationToken = default) =>
        await GetAsync<List<Vp6Version>>(Resolve("planejamento/plan_versao/"), RequireSchema(schema), cancellationToken);

    public Task<IReadOnlyList<Vp6Branch>> GetBranchesAsync(string schema, CancellationToken cancellationToken = default) =>
        GetPagesAsync<Vp6Branch>("planejamento/plan_filial/", RequireSchema(schema), cancellationToken);

    public async Task<Vp6BranchPage> GetBranchesPageAsync(string schema, int page = 1, int pageSize = 1000, CancellationToken cancellationToken = default)
    {
        RequireSchema(schema);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        var uri = Resolve(FormattableString.Invariant($"planejamento/plan_filial/?page={page}&page_size={pageSize}"));
        var result = await GetAsync<Vp6Page<Vp6Branch>>(uri, schema, cancellationToken);
        if (result.Results is null || result.Count < 0 || result.TotalPages < 0 || result.Results.Any(x => x is null))
            throw new Vp6Exception(Vp6Error.InvalidResponse);
        ValidatePageLink(uri, result.Next);
        ValidatePageLink(uri, result.Previous);
        return new(result.Count, result.Next, result.Previous, result.TotalPages, result.Results);
    }

    private static void ValidatePageLink(Uri endpoint, string? link)
    {
        if (string.IsNullOrWhiteSpace(link)) return;
        if (!Uri.TryCreate(endpoint, link, out var uri) || uri.Scheme != endpoint.Scheme ||
            uri.Authority != endpoint.Authority || uri.AbsolutePath != endpoint.AbsolutePath ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new Vp6Exception(Vp6Error.InvalidResponse);
    }

    public Task<IReadOnlyList<Vp6CostCenter>> GetCostCentersAsync(string schema, CancellationToken cancellationToken = default) =>
        GetPagesAsync<Vp6CostCenter>("planejamento/plan_centro_custo/", RequireSchema(schema), cancellationToken);

    public Task<Vp6DreResponse> GetDreAsync(string schema, Vp6DreQuery query, CancellationToken cancellationToken = default)
    {
        RequireSchema(schema);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Visao);
        if (query.DataInicio.HasValue != query.DataFim.HasValue) throw new ArgumentException("Informe ambas as datas ou nenhuma.", nameof(query));
        if (query.DataFim < query.DataInicio) throw new ArgumentException("Período inválido.", nameof(query));
        if (query.Filial.HasValue && query.Filiais is { Count: > 0 })
            throw new ArgumentException("Informe Filial ou Filiais, não ambos.", nameof(query));
        if (query.Filiais?.Any(id => id <= 0) == true || query.Filial <= 0)
            throw new ArgumentException("Os IDs de filial devem ser positivos.", nameof(query));
        var values = new Dictionary<string, string?>
        {
            ["versao"] = query.Versao.ToString(CultureInfo.InvariantCulture),
            ["data_inicio"] = query.DataInicio?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["data_fim"] = query.DataFim?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["visao"] = query.Visao,
            ["incluir_contas"] = query.IncluirContas ? "1" : "0",
            ["filial"] = query.Filial?.ToString(CultureInfo.InvariantCulture),
            ["centro_custo"] = query.CentroCusto?.ToString(CultureInfo.InvariantCulture),
            ["incluir_ano_anterior"] = Bool(query.IncluirAnoAnterior),
            ["incluir_rateio"] = Bool(query.IncluirRateio)
        };
        var queryString = string.Join("&", values.Where(x => x.Value is not null)
            .Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value!)}"));
        foreach (var branchId in query.Filiais?.Distinct() ?? Enumerable.Empty<long>())
            queryString += "&filial=" + branchId.ToString(CultureInfo.InvariantCulture);
        return GetAsync<Vp6DreResponse>(Resolve("dre/painel/?" + queryString), schema, cancellationToken);
    }

    private async Task<IReadOnlyList<T>> GetPagesAsync<T>(string path, string schema, CancellationToken ct)
    {
        var allowed = Resolve(path);
        var next = new Uri(allowed, "?page=1&page_size=1000");
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<T>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (next.Scheme != allowed.Scheme || next.Authority != allowed.Authority ||
                next.AbsolutePath != allowed.AbsolutePath || next.UserInfo.Length != 0 || next.Fragment.Length != 0 ||
                !visited.Add(next.AbsoluteUri))
                throw new Vp6Exception(Vp6Error.InvalidResponse);
            var page = await GetAsync<Vp6Page<T>>(next, schema, ct);
            if (page.Results is null || page.Count < 0) throw new Vp6Exception(Vp6Error.InvalidResponse);
            results.AddRange(page.Results);
            if (string.IsNullOrWhiteSpace(page.Next)) return results;
            if (!Uri.TryCreate(next, page.Next, out var resolved)) throw new Vp6Exception(Vp6Error.InvalidResponse);
            next = resolved;
        }
    }

    private async Task<T> GetAsync<T>(Uri uri, string? schema, CancellationToken ct)
    {
        var access = await tokens.GetAccessAsync(ct);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            if (schema is not null) request.Headers.Add("x-tenant-domain", schema);
            using var response = await transport.SendAsync(request, ct);
            if (attempt == 0 && response.StatusCode == HttpStatusCode.Unauthorized)
            {
                access = await tokens.RecoverAsync(access, ct);
                continue;
            }
            Vp6Transport.EnsureSuccess(response);
            return await Vp6Transport.ReadAsync<T>(response, ct);
        }
        throw new Vp6Exception(Vp6Error.Authentication);
    }

    private Uri Resolve(string path) => new(options.Value.GetBaseUri(), path);
    private static string? Bool(bool? value) => value.HasValue ? (value.Value ? "true" : "false") : null;
    private static string RequireSchema(string schema)
    {
        if (string.IsNullOrWhiteSpace(schema) || schema.Any(char.IsControl))
            throw new ArgumentException("Informe o schema_name da consulta.", nameof(schema));
        return schema;
    }
}
