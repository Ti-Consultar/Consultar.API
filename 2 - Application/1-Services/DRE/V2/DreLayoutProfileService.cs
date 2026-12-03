using _2___Application._2_Dto_s.DRE.V2;
using _4_InfraData._1_Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace _2___Application._1_Services.DRE.V2;

public sealed class DreLayoutOptions
{
    public const string SectionName = "DreLayout";
    public List<DreLayoutScope> OtherOperatingResultsV2 { get; set; } = new();
}

public sealed class DreLayoutScope
{
    public int GroupId { get; set; }
    public int AccountPlanId { get; set; }
}

/// <summary>Explicit opt-in by group AND plan. No financial source data is modified.</summary>
public sealed class DreLayoutProfileService(CoreServiceDbContext context, IOptions<DreLayoutOptions> options)
{
    public async Task<bool> IsEnabledAsync(int accountPlanId, CancellationToken ct = default)
    {
        var groups = options.Value.OtherOperatingResultsV2
            .Where(s => s.AccountPlanId == accountPlanId && s.AccountPlanId > 0 && s.GroupId > 0)
            .Select(s => s.GroupId).Distinct().ToArray();
        if (groups.Length == 0) return false;
        return await context.AccountPlans.AsNoTracking().AnyAsync(p => p.Id == accountPlanId &&
            groups.Contains(p.GroupId), ct);
    }

    public async Task<DreV2Response> ApplyAsync(int plan, DreV2Response response, CancellationToken ct = default) =>
        await IsEnabledAsync(plan, ct) ? DreOperatingResultsLayout.Apply(response) : response;
}

public static class DreOperatingResultsLayout
{
    public const string GroupCode = "OTHER_OPERATING_RESULTS_TOTAL";
    private static readonly string[] Children =
        ["OTHER_OPERATING_RESULTS", "CAPITAL_GAINS_AND_LOSSES", "OTHER_NON_OPERATING_INCOME"];

    private static DreStructureRowDto Adjust(DreStructureRowDto row) => row.Code switch
    {
        "COST_OF_SERVICES" => row with { Name = "(-) Custos Operacionais" },
        "VARIABLE_EXPENSES" => row with { Name = "(-) Despesas Variáveis" },
        "OTHER_OPERATING_RESULTS" => row with { ParentCode = GroupCode, Level = 1, DisplayOrder = 242 },
        "CAPITAL_GAINS_AND_LOSSES" => row with { ParentCode = GroupCode, Level = 1, DisplayOrder = 244 },
        "OTHER_NON_OPERATING_INCOME" => row with { ParentCode = GroupCode, Level = 1, DisplayOrder = 246,
            Name = "Outras Receitas Operacionais" },
        _ => row
    };

    private static DreStructureRowDto Group() => new(GroupCode, "(+/-) Outros Resultados Operacionais",
        "section", "currency", 240, 0, null, false, new DreRowSourceDto { SourceType = DreRowCatalog.Calculated });

    public static DreStructureDto Apply(DreStructureDto structure)
    {
        if (structure.Rows.Count == 0) return structure;
        return structure with { Rows = structure.Rows.Where(r => r.Code != GroupCode).Select(Adjust)
            .Append(Group()).OrderBy(r => r.DisplayOrder).ToArray() };
    }

    public static DreV2Response Apply(DreV2Response response)
    {
        if (response.Data.Rows.Count == 0) return response;
        var original = response.Data.Rows.ToDictionary(r => r.Code);
        foreach (var code in Children.Concat(new[] { "CONTRIBUTION_MARGIN", "OPERATING_EXPENSES", "OPERATING_PROFIT", "EBIT" }))
            if (!original.ContainsKey(code)) throw new DreV2MappingException($"Perfil DRE: linha obrigatória ausente: {code}.");

        var values = new Dictionary<string, Dictionary<string, decimal?>>();
        foreach (var period in response.Data.Periods)
        foreach (var column in period.Columns)
        {
            decimal? Get(string code) => original[code].Values.GetValueOrDefault(column.Key)?.GetValueOrDefault(period.Key);
            var total = Children.Select(Get).ToArray();
            decimal? sum = total.All(v => v.HasValue) ? total.Sum(v => v!.Value) : null;
            if (!values.TryGetValue(column.Key, out var cells)) values[column.Key] = cells = new();
            cells[period.Key] = sum;

            // This profile is presentation-only. Reject incompatible data instead of changing profit or hiding a difference.
            var profit = Get("OPERATING_PROFIT");
            var expected = Get("CONTRIBUTION_MARGIN") + Get("OPERATING_EXPENSES") + sum;
            var ebit = Get("EBIT");
            if ((profit.HasValue && expected.HasValue && Math.Round(profit.Value - expected.Value, 2) != 0m) ||
                (profit.HasValue && ebit.HasValue && Math.Round(profit.Value - ebit.Value, 2) != 0m))
                throw new DreV2MappingException($"Perfil DRE OutrosResultadosOperacionaisV2 incompatível com os valores em " +
                    $"{column.Key}/{period.Key}. A reorganização alteraria o Lucro Operacional ou o Lucro Antes do Resultado Financeiro. " +
                    "Revise Ganhos e Perdas de Capital, Outras Receitas e Outros Resultados. Nenhum valor foi alterado.");
        }

        var rows = response.Data.Rows.Where(r => r.Code != GroupCode).Select(row =>
        {
            var metadata = Adjust(new(row.Code, row.Name, row.RowType, row.ValueType, row.DisplayOrder,
                row.Level, row.ParentCode, false, row.Source));
            return new DreRowDto { Code = row.Code, Name = metadata.Name, RowType = row.RowType,
                ValueType = row.ValueType, DisplayOrder = metadata.DisplayOrder, Level = metadata.Level,
                ParentCode = metadata.ParentCode, Source = row.Source, Expandable = row.Expandable,
                Values = row.Values, Details = row.Code == "OPERATING_EXPENSES"
                    ? AggregateDetails(response, response.Data.Rows.Where(r => r.ParentCode == "OPERATING_EXPENSES" && !Children.Contains(r.Code)))
                    : row.Details };
        }).ToList();
        var group = Group();
        rows.Add(new DreRowDto { Code = group.Code, Name = group.Name, RowType = group.RowType,
            ValueType = group.ValueType, DisplayOrder = group.DisplayOrder, Level = group.Level,
            Source = group.Source, Expandable = true, Values = values,
            Details = AggregateDetails(response, Children.Select(c => original[c])) });
        return new DreV2Response { Warnings = response.Warnings, Data = new DreV2DataDto {
            Periods = response.Data.Periods, Scenarios = response.Data.Scenarios,
            Rows = rows.OrderBy(r => r.DisplayOrder).ToArray() } };
    }

    private static DreRowDetailsMetadataDto AggregateDetails(DreV2Response response, IEnumerable<DreRowDto> children)
    {
        var sources = children.ToArray();
        var details = new DreRowDetailsMetadataDto { Available = true, Data = new() };
        foreach (var period in response.Data.Periods)
        foreach (var column in period.Columns)
        {
            var entries = sources.SelectMany(r => r.Details.Data?.GetValueOrDefault(column.Key)?.GetValueOrDefault(period.Key)
                ?? Array.Empty<DreDetailEntryDto>()).ToArray();
            if (!details.Data.TryGetValue(column.Key, out var data)) details.Data[column.Key] = data = new();
            if (!details.Counts.TryGetValue(column.Key, out var counts)) details.Counts[column.Key] = counts = new();
            data[period.Key] = entries;
            counts[period.Key] = entries.Length;
        }
        return details;
    }
}
