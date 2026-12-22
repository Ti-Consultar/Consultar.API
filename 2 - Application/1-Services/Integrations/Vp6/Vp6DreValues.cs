using System.Globalization;
using System.Text.Json;

namespace _2___Application._1_Services.Integrations.Vp6;

/// <summary>Validates the source graph before reading aggregate financial values.</summary>
public sealed class Vp6DreValues
{
    private readonly Dictionary<(string, long), Vp6DreLine> lines = new();
    private readonly Dictionary<(string, long), HashSet<(string, long)>> edges = new();
    private readonly ILookup<int, Vp6DreMappingItemDto> mappings;
    public IReadOnlyList<string> Months { get; }

    public Vp6DreValues(Vp6DreResponse response, IReadOnlyList<Vp6DreMappingItemDto> mappings, int year)
    {
        this.mappings = mappings.ToLookup(m => m.DestinationClassificationId);
        if (response?.Meses is null || response.Linhas is null)
            throw new Vp6Exception(Vp6Error.InvalidResponse);
        if (response.Meses.Any(m => !DateOnly.TryParseExact(m, "yyyy-MM", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || date.Year != year) ||
            response.Meses.Distinct().Count() != response.Meses.Count)
            throw new Vp6Exception(Vp6Error.InvalidResponse);
        Months = response.Meses.OrderBy(m => m).ToArray();
        var references = new List<((string, long) Parent, long Id)>();
        void Read(Vp6DreLine line, (string, long)? parent, int depth)
        {
            if (depth > 64 || line is null || string.IsNullOrWhiteSpace(line.Tipo)) throw new Vp6Exception(Vp6Error.InvalidResponse);
            (string, long)? key = line.Id.HasValue ? (line.Tipo, line.Id.Value) : null;
            if (key.HasValue)
            {
                if (!lines.TryAdd(key.Value, line))
                    throw Error("AmbiguousSource", $"Origem VP6 duplicada: {key.Value}.");
                edges[key.Value] = [];
                if (parent.HasValue) edges[parent.Value].Add(key.Value);
            }
            foreach (var child in line.Children ?? [])
            {
                if (child.ValueKind == JsonValueKind.Object) Read(Vp6DreLine.ReadChild(child), key ?? parent, depth + 1);
                else if (child.TryGetInt64(out var id) && (key ?? parent).HasValue)
                    references.Add(((key ?? parent)!.Value, id));
                else throw new Vp6Exception(Vp6Error.InvalidResponse);
            }
        }
        try { foreach (var line in response.Linhas) Read(line, null, 0); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        { throw new Vp6Exception(Vp6Error.InvalidResponse); }
        // Flat VP6 rows can express their ancestry through grupo_id/subgrupo_id.
        foreach (var (key, line) in lines)
        {
            if (line.GrupoId is long group && lines.ContainsKey(("GRUPO", group)) && key != ("GRUPO", group))
                edges[("GRUPO", group)].Add(key);
            if (line.SubgrupoId is long subgroup && lines.ContainsKey(("SUBGRUPO", subgroup)) && key != ("SUBGRUPO", subgroup))
                edges[("SUBGRUPO", subgroup)].Add(key);
        }
        var unresolved = new HashSet<(string, long)>();
        foreach (var (parent, id) in references)
        {
            var candidates = lines.Keys.Where(k => k.Item2 == id).ToArray();
            if (candidates.Length != 1) unresolved.Add(parent);
            else edges[parent].Add(candidates[0]);
        }
        var selected = mappings.Select(m => (m.SourceType, m.SourceId)).ToHashSet();
        var covered = new Dictionary<(string, long), (string, long)>();
        foreach (var source in selected.OrderBy(k => k.SourceType).ThenBy(k => k.SourceId))
        {
            if (!lines.ContainsKey(source)) throw Error("SourceNotFound", $"Origem VP6 ausente: {source}.");
            var visited = new HashSet<(string, long)>();
            var active = new HashSet<(string, long)>();
            void Visit((string, long) node)
            {
                if (active.Count > 64) throw Error("InvalidHierarchy", "A estrutura VP6 excede a profundidade suportada.");
                if (!active.Add(node)) throw Error("InvalidHierarchy", "A estrutura VP6 contém um ciclo.");
                if (unresolved.Contains(node)) throw Error("AmbiguousReference", $"Não foi possível resolver as referências VP6 de {node}.");
                if (visited.Add(node)) foreach (var child in edges[node]) Visit(child);
                active.Remove(node);
            }
            Visit(source);
            var overlap = visited.Where(k => k != source && selected.Contains(k)).OrderBy(k => k.Item1).ThenBy(k => k.Item2).ToArray();
            if (overlap.Length > 0)
                throw Error("SourceOverlap", $"Origens VP6 sobrepostas: {source} e {overlap[0]}. Remova o vínculo do agregado ou de seus descendentes.");
            foreach (var node in visited)
            {
                if (covered.TryGetValue(node, out var previous))
                    throw Error("SourceOverlap", $"Origens VP6 sobrepostas: {previous} e {source}, com descendente comum {node}. Revise o De/Para.");
                covered[node] = source;
            }
        }
    }

    public bool HasScenario(string month, string suffix) => lines.Values.Any(l =>
        l.Fields.TryGetValue(month + suffix, out var value) && value.ValueKind != JsonValueKind.Null);

    public bool IsMapped(int classificationId) => mappings.Contains(classificationId);

    public decimal? Get(int classificationId, string month, string suffix)
    {
        if (!IsMapped(classificationId)) return null;
        decimal total = 0;
        foreach (var source in mappings[classificationId])
        {
            var line = lines[(source.SourceType, source.SourceId)];
            if (!line.Fields.TryGetValue(month + suffix, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
                throw new Vp6Exception(Vp6Error.InvalidResponse);
            total += number;
        }
        return total;
    }

    private static Vp6DreMappingException Error(string code, string message) => new(409, code, message);
}
