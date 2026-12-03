using System.Text.Json;
using _2___Application._1_Services.DRE.V2;
using _2___Application._2_Dto_s.DRE.V2;
using _2___Application._2_Dto_s.TotalizerClassification;
using _3_Domain._1_Entities;
using _4_InfraData._1_Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace ConsultarMRP.Tests.DRE.V2;

public sealed class DreLayoutProfileTests
{
    [Theory]
    [InlineData(7006, 6006, true)]
    [InlineData(7007, 6006, false)] // Same group is not enough.
    [InlineData(7006, 6007, false)] // Same plan ID in another environment is not enough.
    [InlineData(7007, 6007, false)]
    public async Task Only_the_explicit_plan_and_group_are_enabled(int plan, int group, bool enabled)
    {
        using var db = Db();
        db.AccountPlans.Add(new AccountPlansModel { Id = plan, GroupId = group });
        await db.SaveChangesAsync();
        var service = Service(db);
        Assert.Equal(enabled, await service.IsEnabledAsync(plan));
        var report = Report();
        var before = JsonSerializer.Serialize(report);
        var result = await service.ApplyAsync(plan, report);
        Assert.Equal(enabled, result.Data.Rows.Any(r => r.Code == DreOperatingResultsLayout.GroupCode));
        Assert.Equal(enabled ? "(-) Custos Operacionais" : "Custos Operacionais",
            result.Data.Rows.Single(r => r.Code == "COST_OF_SERVICES").Name);
        Assert.Equal(enabled ? "(-) Despesas Variáveis" : "Despesas Variáveis",
            result.Data.Rows.Single(r => r.Code == "VARIABLE_EXPENSES").Name);
        Assert.Equal(before, JsonSerializer.Serialize(report));
        if (!enabled) Assert.Same(report, result);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Missing_configuration_or_missing_plan_preserves_the_exact_response()
    {
        using var db = Db();
        var report = Report();
        Assert.Same(report, await Service(db).ApplyAsync(7006, report));
        db.AccountPlans.Add(new AccountPlansModel { Id = 7006, GroupId = 6006 });
        await db.SaveChangesAsync();
        var disabled = new DreLayoutProfileService(db, Options.Create(new DreLayoutOptions()));
        Assert.Same(report, await disabled.ApplyAsync(7006, report));
    }

    [Fact]
    public void All_months_accumulated_and_annual_columns_preserve_values_sources_and_signs()
    {
        var report = Report();
        var before = JsonSerializer.Serialize(report);
        var result = DreOperatingResultsLayout.Apply(report);
        var rows = result.Data.Rows.ToDictionary(r => r.Code);
        var subtotal = rows[DreOperatingResultsLayout.GroupCode];
        Assert.Equal(14, result.Data.Periods.Count);
        foreach (var old in report.Data.Rows)
        {
            Assert.Equal(JsonSerializer.Serialize(old.Values), JsonSerializer.Serialize(rows[old.Code].Values));
            Assert.Same(old.Source, rows[old.Code].Source);
        }
        foreach (var period in result.Data.Periods)
        foreach (var column in period.Columns)
        {
            decimal? Value(string code) => rows[code].Values[column.Key][period.Key];
            Assert.Equal(Value("OTHER_OPERATING_RESULTS"), subtotal.Values[column.Key][period.Key]);
            Assert.Equal(Value("OPERATING_PROFIT"), Value("CONTRIBUTION_MARGIN") + Value("OPERATING_EXPENSES") +
                subtotal.Values[column.Key][period.Key]);
            Assert.Equal(Value("OPERATING_PROFIT"), Value("EBIT"));
        }
        Assert.Equal(-50m, subtotal.Values["realizado"]["2026-02"]);
        Assert.Equal(228288.57m, rows["OPERATING_PROFIT"].Values["realizado"]["2026-10"]);
        Assert.Equal(-1676828.32m, rows["OPERATING_EXPENSES"].Values["realizado"]["2026-10"]);
        Assert.Equal("Outras Receitas Operacionais", rows["OTHER_NON_OPERATING_INCOME"].Name);
        Assert.Equal(3, rows.Values.Count(r => r.ParentCode == subtotal.Code));
        Assert.Equal(4, rows.Values.Count(r => r.ParentCode == "OPERATING_EXPENSES"));
        Assert.True(subtotal.DisplayOrder > rows["ADMINISTRATIVE_GENERAL_EXPENSES"].DisplayOrder);
        Assert.True(rows["OTHER_NON_OPERATING_INCOME"].DisplayOrder < rows["OPERATING_PROFIT"].DisplayOrder);
        Assert.Equal(before, JsonSerializer.Serialize(report));
        Assert.Equal(JsonSerializer.Serialize(result), JsonSerializer.Serialize(DreOperatingResultsLayout.Apply(result)));
    }

    [Fact]
    public void Detail_counts_and_entries_follow_the_new_groups()
    {
        var rows = DreOperatingResultsLayout.Apply(Report()).Data.Rows.ToDictionary(r => r.Code);
        var otherEntries = rows["OTHER_OPERATING_RESULTS"].Details.Data!["realizado"]["2026-01"];
        var expenseEntries = rows["OPERATING_EXPENSES"].Details.Data!["realizado"]["2026-01"];
        Assert.DoesNotContain(expenseEntries, e => otherEntries.Any(o => o.Id == e.Id));
        Assert.Equal(4, expenseEntries.Count);
        var group = rows[DreOperatingResultsLayout.GroupCode];
        Assert.Equal(3, group.Details.Counts["realizado"]["2026-01"]);
        Assert.Contains(group.Details.Data!["realizado"]["2026-01"], e => otherEntries.Any(o => o.Id == e.Id));
        Assert.Empty(group.Details.Data["rolling"]["annual-rolling"]);
    }

    [Theory]
    [InlineData("CAPITAL_GAINS_AND_LOSSES", "realizado", "2026-10")]
    [InlineData("OTHER_NON_OPERATING_INCOME", "orcado", "2026-12")]
    [InlineData("EBIT", "rolling", "annual-rolling")]
    [InlineData("OPERATING_PROFIT", "realizado", "accumulated")]
    public void Incompatible_values_fail_without_mutating_the_report(string code, string scenario, string period)
    {
        var report = Report();
        report.Data.Rows.Single(r => r.Code == code).Values[scenario][period] += 10m;
        var before = JsonSerializer.Serialize(report);
        var error = Assert.Throws<DreV2MappingException>(() => DreOperatingResultsLayout.Apply(report));
        Assert.Contains($"{scenario}/{period}", error.Message);
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Unknown_values_are_not_converted_to_zero()
    {
        var report = Report();
        report.Data.Rows.Single(r => r.Code == "CAPITAL_GAINS_AND_LOSSES").Values["orcado"]["2026-01"] = null;
        var group = DreOperatingResultsLayout.Apply(report).Data.Rows.Single(r => r.Code == DreOperatingResultsLayout.GroupCode);
        Assert.Null(group.Values["orcado"]["2026-01"]);
    }

    private static CoreServiceDbContext Db() => new(new DbContextOptionsBuilder<CoreServiceDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static DreLayoutProfileService Service(CoreServiceDbContext db) => new(db, Options.Create(new DreLayoutOptions {
        OtherOperatingResultsV2 = [new() { GroupId = 6006, AccountPlanId = 7006 }] }));

    private static DreV2Response Report()
    {
        var fixture = new DreV2Fixture();
        var months = Enumerable.Range(1, 12);
        var report = DreV2Mapper.Map(new PainelBalancoComparativoResponse {
            Realizado = fixture.CreatePanel("realizado", 0, months),
            Orcado = fixture.CreatePanel("orcado", 1000, months),
            Variacao = fixture.CreatePanel("variacao", -2000, months) }, 2026);
        var rows = report.Data.Rows.ToDictionary(r => r.Code);
        foreach (var period in report.Data.Periods)
        foreach (var column in period.Columns)
        {
            void Set(string code, decimal value) => rows[code].Values[column.Key][period.Key] = value;
            Set("CAPITAL_GAINS_AND_LOSSES", 0m);
            Set("OTHER_NON_OPERATING_INCOME", 0m);
            var contribution = 1684364.61m;
            var expenses = -1676828.32m;
            var other = period.Key == "2026-02" ? -50m : 220752.28m;
            Set("CONTRIBUTION_MARGIN", contribution);
            Set("OPERATING_EXPENSES", expenses);
            Set("OTHER_OPERATING_RESULTS", other);
            Set("OPERATING_PROFIT", contribution + expenses + other);
            Set("EBIT", contribution + expenses + other);
        }
        return report;
    }
}
