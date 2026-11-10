using System.Text.Json;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed record Vp6DreStructureNodeDto(string Type, long? Id, string? Name, string? Code,
    long? ParentId, string? ParentType, int? Position, string? Format,
    IReadOnlyList<Vp6DreStructureNodeDto> Children, IReadOnlyList<long> ReferenceIds);

public sealed record Vp6DreStructureDto(int AccountPlanId, int IntegrationId, long Versao, string Visao,
    bool IncluirContas, IReadOnlyList<Vp6DreStructureNodeDto> Groups,
    IReadOnlyList<Vp6DreStructureNodeDto> CalculatedNodes, IReadOnlyList<Vp6DreStructureNodeDto> OtherNodes);

public static class Vp6DreStructureHelper
{
    public static Vp6DreStructureDto Extract(Vp6DreResponse response, int accountPlanId, int integrationId,
        long versao, string visao, bool incluirContas)
    {
        try
        {
            if (response?.Linhas is null) throw new JsonException();
            var nodes = response.Linhas.Select(line => Read(line, null, null, 0)).ToArray();
            return new(accountPlanId, integrationId, versao, visao, incluirContas,
                nodes.Where(n => n.Type is "GRUPO" or "SUBGRUPO").ToArray(),
                nodes.Where(n => n.Type is "AGREGADOR" or "INDICADOR").ToArray(),
                nodes.Where(n => n.Type is not ("GRUPO" or "SUBGRUPO" or "AGREGADOR" or "INDICADOR")).ToArray());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        { throw new Vp6Exception(Vp6Error.InvalidResponse); }
    }

    private static Vp6DreStructureNodeDto Read(Vp6DreLine line, long? parentId, string? parentType, int depth)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.Tipo) || depth > 64) throw new JsonException();
        var children = new List<Vp6DreStructureNodeDto>();
        var references = new List<long>();
        foreach (var child in line.Children ?? [])
        {
            if (child.ValueKind == JsonValueKind.Object)
                children.Add(Read(Vp6DreLine.ReadChild(child), line.Id, line.Tipo, depth + 1));
            else if (child.ValueKind == JsonValueKind.Number && child.TryGetInt64(out var id))
                references.Add(id); // VP6 calculated lines can contain references; never invent their type.
            else throw new JsonException();
        }
        return new(line.Tipo, line.Id, line.Nome, line.Codigo, parentId, parentType, line.Posicao,
            line.Format, children.ToArray(), references.ToArray());
    }
}
