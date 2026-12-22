using _2___Application._1_Services.FinancialReports;
using _2___Application._1_Services.Integrations.Vp6;
using _2___Application._2_Dto_s.DRE.V2;
using System.Globalization;

namespace _2___Application._1_Services.DRE.V2;

/// <summary>Composes VP6 aggregates without creating synthetic MRP transactions.</summary>
public static class DreVp6Composer
{
    public static DreV2Response Compose(DreStructureDto structure, Vp6DreValues external,
        DreV2Response? localActual, int year)
    {
        var budgetMonths = external.Months.Where(m => external.HasScenario(m, "_plan")).ToArray();
        var actualMonths = localActual is null
            ? external.Months.Where(m => external.HasScenario(m, "_real")).ToArray()
            : localActual.Data.Periods.Where(p => p.Type == "month").Select(p => p.Key).ToArray();
        var months = budgetMonths.Concat(actualMonths).Distinct().OrderBy(m => m).ToArray();
        var scenarios = new[] { new DreScenarioDto { Key = "orcado", Label = "Orçado", DisplayOrder = 1 },
            new DreScenarioDto { Key = "realizado", Label = "Realizado", DisplayOrder = 2 },
            new DreScenarioDto { Key = "variacao", Label = "Variação", DisplayOrder = 3 } };
        var columns = scenarios.Select(s => new DrePeriodColumnDto { Key = s.Key, Label = s.Label,
            DisplayOrder = s.DisplayOrder, Type = s.Key == "orcado" ? "budget" : s.Key == "realizado" ? "actual" : "variation" }).ToArray();
        var periods = months.Select(m => new DrePeriodDto { Key = m, Year = year, Month = int.Parse(m[5..]),
            Label = CultureInfo.GetCultureInfo("pt-BR").DateTimeFormat.GetMonthName(int.Parse(m[5..])),
            Type = "month", DisplayOrder = int.Parse(m[5..]), Columns = columns }).ToList();
        periods.Add(new DrePeriodDto { Key = "accumulated", Label = "Acumulado", Year = year,
            Type = "accumulated", DisplayOrder = 13, Columns = columns });
        periods.Add(new DrePeriodDto { Key = "annual-rolling", Label = year.ToString(), Year = year,
            Type = "rolling", DisplayOrder = 14, Columns = [columns[0],
                new DrePeriodColumnDto { Key = "rolling", Label = "Rolling", Type = "rolling", DisplayOrder = 2 }, columns[2]] });
        var localRows = localActual?.Data.Rows.ToDictionary(r => r.Code) ?? new();
        var rows = structure.Rows.Select(s => new DreRowDto { Code = s.Code, Name = s.Name,
            RowType = s.RowType, ValueType = s.ValueType, DisplayOrder = s.DisplayOrder, Level = s.Level,
            ParentCode = s.ParentCode, Source = s.Source,
            Expandable = structure.Rows.Any(c => c.ParentCode == s.Code) || localRows.GetValueOrDefault(s.Code)?.Details.Available == true,
            Details = ActualDetails(localRows.GetValueOrDefault(s.Code)),
            Values = new() { ["orcado"] = new(), ["realizado"] = new(), ["variacao"] = new(), ["rolling"] = new() }
        }).ToArray();
        var byCode = rows.ToDictionary(r => r.Code);
        var mapped = rows.Where(r => r.Source.ClassificationId is int id && external.IsMapped(id))
            .Select(r => r.Code).ToHashSet();
        foreach (var month in months)
        {
            foreach (var scenario in new[] { "orcado", "realizado" })
            {
                if (scenario == "realizado" && localActual is not null)
                {
                    foreach (var row in rows)
                        row.Values[scenario][month] = Value(localRows.GetValueOrDefault(row.Code), scenario, month);
                    continue;
                }
                foreach (var row in rows.Where(r => r.Source.ClassificationId.HasValue))
                {
                    var value = external.Get(row.Source.ClassificationId!.Value, month, scenario == "orcado" ? "_plan" : "_real");
                    row.Values[scenario][month] = row.Code == "EBITDA_DEPRECIATION_ADDBACK" ? -value : value;
                }
                Calculate(byCode, mapped, scenario, month);
            }
            Variation(rows, month);
        }
        foreach (var scenario in new[] { "orcado", "realizado" })
        {
            var available = scenario == "orcado" ? budgetMonths : actualMonths;
            foreach (var row in rows.Where(r => r.ValueType != "percentage"))
                row.Values[scenario]["accumulated"] = Sum(available.Select(m => Value(row, scenario, m)));
            Percentages(byCode, scenario, "accumulated");
        }
        Variation(rows, "accumulated");
        var selection = RollingPeriodSelector.Select(actualMonths.Select(m => int.Parse(m[5..])), budgetMonths.Select(m => int.Parse(m[5..])));
        foreach (var row in rows.Where(r => r.ValueType != "percentage"))
        {
            row.Values["orcado"]["annual-rolling"] = Sum(budgetMonths.Select(m => Value(row, "orcado", m)));
            row.Values["rolling"]["annual-rolling"] = Sum(selection.Select(s => Value(row,
                s.Source == RollingPeriodSource.Realized ? "realizado" : "orcado", $"{year:D4}-{s.Month:D2}")));
        }
        Percentages(byCode, "orcado", "annual-rolling");
        Percentages(byCode, "rolling", "annual-rolling");
        Variation(rows, "annual-rolling", "rolling");
        return new DreV2Response { Data = new DreV2DataDto { Periods = periods, Scenarios = scenarios, Rows = rows } };
    }

    private static DreRowDetailsMetadataDto ActualDetails(DreRowDto? local)
    {
        if (local is null) return new();
        return new DreRowDetailsMetadataDto { Available = local.Details.Available,
            Counts = local.Details.Counts.TryGetValue("realizado", out var counts) ? new() { ["realizado"] = counts } : new(),
            Data = local.Details.Data?.TryGetValue("realizado", out var data) == true ? new() { ["realizado"] = data } : null };
    }

    private static decimal? Value(DreRowDto? row, string scenario, string period) =>
        row?.Values.GetValueOrDefault(scenario)?.GetValueOrDefault(period);

    // Missing values in a mapped component or period must propagate through the calculation.
    private static decimal? Sum(IEnumerable<decimal?> values)
    {
        var items = values.ToArray();
        return items.Length == 0 || items.Any(v => !v.HasValue) ? null : items.Sum(v => v!.Value);
    }

    private static void Calculate(Dictionary<string, DreRowDto> rows, IReadOnlySet<string> mapped, string scenario, string period)
    {
        // Unmapped rows stay blank. Only configured inputs participate in formulas.
        decimal? Get(string code) => mapped.Contains(code) ? Value(rows[code], scenario, period) : 0m;
        void Set(string code, decimal? value) { if (rows.TryGetValue(code, out var row)) row.Values[scenario][period] = value; }
        decimal? Section(string code)
        {
            var inputs = rows.Values.Where(r => r.ParentCode == code && mapped.Contains(r.Code)
                && r.Code != "OTHER_OPERATING_RESULTS").Select(r => Value(r, scenario, period)).ToArray();
            var total = Sum(inputs);
            Set(code, total);
            return inputs.Length == 0 && code != "GROSS_REVENUE" ? 0m : total;
        }
        decimal? Subtotal(string code) => Value(rows.GetValueOrDefault(code), scenario, period);
        Set("NET_REVENUE", Section("GROSS_REVENUE") + Section("GROSS_REVENUE_DEDUCTIONS"));
        Set("GROSS_PROFIT", Subtotal("NET_REVENUE") + Get("COST_OF_GOODS") + Get("COST_OF_SERVICES") + Get("VARIABLE_COSTS"));
        Set("CONTRIBUTION_MARGIN", Subtotal("GROSS_PROFIT") + Get("VARIABLE_EXPENSES"));
        Set("OPERATING_PROFIT", Subtotal("CONTRIBUTION_MARGIN") + Section("OPERATING_EXPENSES") + Get("OTHER_OPERATING_RESULTS"));
        Set("EBIT", Subtotal("OPERATING_PROFIT") + Get("OTHER_NON_OPERATING_INCOME") + Get("CAPITAL_GAINS_AND_LOSSES") + Section("OTHER_RESULTS"));
        Set("EBT", Subtotal("EBIT") + Section("FINANCIAL_RESULT"));
        Set("NET_INCOME", Subtotal("EBT") + Get("CSLL_PROVISION") + Get("IRPJ_PROVISION"));
        Set("EBITDA", Subtotal("EBIT") + Get("EBITDA_DEPRECIATION_ADDBACK"));
        Set("NOPAT", Subtotal("EBIT") + Get("CSLL_PROVISION") + Get("IRPJ_PROVISION"));
        Percentages(rows, scenario, period);
    }

    private static void Percentages(Dictionary<string, DreRowDto> rows, string scenario, string period)
    {
        var numerators = new Dictionary<string, string> { ["GROSS_MARGIN_PERCENT"] = "GROSS_PROFIT",
            ["CONTRIBUTION_MARGIN_PERCENT"] = "CONTRIBUTION_MARGIN", ["OPERATING_MARGIN_PERCENT"] = "OPERATING_PROFIT",
            ["EBIT_MARGIN_PERCENT"] = "EBIT", ["EBT_MARGIN_PERCENT"] = "EBT", ["NET_MARGIN_PERCENT"] = "NET_INCOME",
            ["EBITDA_MARGIN_PERCENT"] = "EBITDA", ["NOPAT_MARGIN_PERCENT"] = "NOPAT" };
        var denominator = Value(rows.GetValueOrDefault("NET_REVENUE"), scenario, period);
        foreach (var (code, numeratorCode) in numerators)
        {
            var numerator = Value(rows.GetValueOrDefault(numeratorCode), scenario, period);
            if (rows.TryGetValue(code, out var row)) row.Values[scenario][period] = !numerator.HasValue || !denominator.HasValue
                ? null : denominator == 0 ? 0 : Math.Round(numerator.Value / denominator.Value * 100, 2);
        }
    }

    private static void Variation(IEnumerable<DreRowDto> rows, string period, string actual = "realizado")
    {
        foreach (var row in rows) row.Values["variacao"][period] = Value(row, actual, period) - Value(row, "orcado", period);
        // Preserve the MRP convention: percentage of the variation amounts, not percentage-point subtraction.
        Percentages(rows.ToDictionary(r => r.Code), "variacao", period);
    }
}
