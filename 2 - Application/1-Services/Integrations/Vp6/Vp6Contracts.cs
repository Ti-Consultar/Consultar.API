using System.Text.Json;
using System.Text.Json.Serialization;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed record Vp6Organization(string? SchemaName, string? Name);
public sealed record Vp6Version
{
    public long Id { get; init; }
    public string? Nome { get; init; }
    // These fields have not been constrained to an enum or a date-only wire format.
    public string? Tipo { get; init; }
    public string? DataMesInicio { get; init; }
    public string? DataMesFim { get; init; }
    public string? DataCorte { get; init; }
    public bool? IsActive { get; init; }
    public bool? IsVisible { get; init; }
    public bool? IsDeleted { get; init; }
    public JsonElement? ParentVersao { get; init; }
    public JsonElement? CopyVersao { get; init; }
    public JsonElement? User { get; init; }
}
public sealed record Vp6Branch
{
    public long Id { get; init; }
    public string? Nome { get; init; }
    public string? Codigo { get; init; }
    public string? Marca { get; init; }
    [JsonPropertyName("nome_dealernet")] public string? NomeDealernet { get; init; }
    [JsonPropertyName("ativo_integracao")] public bool? AtivoIntegracao { get; init; }
    public string? Label { get; init; }
}
public sealed record Vp6CostCenter
{
    public long Id { get; init; }
    public string? Nome { get; init; }
    public string? Codigo { get; init; }
    public string? Label { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
}
internal sealed record Vp6Page<T>(int Count, string? Next, string? Previous, int? TotalPages, List<T>? Results);

public sealed record Vp6BranchPage(int Count, string? Next, string? Previous,
    [property: JsonPropertyName("total_pages")] int? TotalPages, IReadOnlyList<Vp6Branch> Results);

public sealed record Vp6DreQuery(long Versao, DateOnly? DataInicio, DateOnly? DataFim, string Visao, bool IncluirContas)
{
    // Legacy single-branch filter used by existing callers.
    public long? Filial { get; init; }
    public IReadOnlyList<long>? Filiais { get; init; }
    public long? CentroCusto { get; init; }
    public bool? IncluirAnoAnterior { get; init; }
    public bool? IncluirRateio { get; init; }
}
public sealed record Vp6DreResponse
{
    public required List<string> Meses { get; init; }
    public bool? IncluirAnoAnterior { get; init; }
    public required List<Vp6DreLine> Linhas { get; init; }
}
public sealed record Vp6DreLine
{
    public string? Tipo { get; init; }
    public long? Id { get; init; }
    public string? Nome { get; init; }
    public string? Codigo { get; init; }
    public long? GrupoId { get; init; }
    public long? SubgrupoId { get; init; }
    public int? Posicao { get; init; }
    public string? Format { get; init; }
    // JsonElement preserves objects AND numeric references without double conversion.
    public List<JsonElement>? Children { get; init; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Fields { get; init; } = new();

    public decimal? GetFinancialValue(string key) =>
        Fields.TryGetValue(key, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetDecimal() : null;

    public static Vp6DreLine ReadChild(JsonElement child) =>
        child.ValueKind == JsonValueKind.Object
            ? child.Deserialize<Vp6DreLine>(Vp6Json.Options) ?? throw new JsonException()
            : throw new ArgumentException("O filho é uma referência, não uma linha.", nameof(child));
}
internal static class Vp6Json
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };
}
