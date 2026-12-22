using System.Text.Json;
using _2___Application._1_Services;
using _2___Application._1_Services.DRE.V2;
using _2___Application._1_Services.Integrations.Vp6;
using _2___Application._2_Dto_s.DRE.V2;
using ConsultarMRP.Tests.DRE.V2;
using Xunit;
using _3_Domain._1_Entities;
using _3_Domain._2_Enum_s;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ConsultarMRP.API.Controllers;

namespace ConsultarMRP.Tests.Integrations;

public sealed class Vp6DreReportTests
{
    private static Vp6DreMappingItemDto Mapping(string type, long id, int destination = 1) =>
        new(Guid.NewGuid(), type, id, null, null, destination, null, true);
    private static Vp6DreLine Line(long id, decimal? budget, decimal? actual = null) => new()
    {
        Tipo = "CONTA", Id = id, Fields = new() { ["2026-01_plan"] = JsonSerializer.SerializeToElement(budget),
            ["2026-01_real"] = JsonSerializer.SerializeToElement(actual) }
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nested_and_flat_overlap_have_predictable_error(bool nested)
    {
        var response = new Vp6DreResponse { Meses = ["2026-01"], Linhas = nested
            ? [new Vp6DreLine { Tipo = "GRUPO", Id = 1, Children = [JsonSerializer.SerializeToElement(new { tipo = "CONTA", id = 2 })] }]
            : [new Vp6DreLine { Tipo = "GRUPO", Id = 1 }, new Vp6DreLine { Tipo = "CONTA", Id = 2, GrupoId = 1 }] };
        var ex = Assert.Throws<Vp6DreMappingException>(() => new Vp6DreValues(response,
            [Mapping("GRUPO", 1), Mapping("CONTA", 2, 2)], 2026));
        Assert.Equal(409, ex.Status);
        Assert.Equal("SourceOverlap", ex.Code);
        Assert.Contains("GRUPO", ex.Message);
        Assert.Contains("CONTA", ex.Message);
    }

    [Fact]
    public void Aggregates_with_shared_references_are_rejected()
    {
        var response = new Vp6DreResponse { Meses = [], Linhas = [Line(1, 10),
            new Vp6DreLine { Tipo = "AGREGADOR", Id = 2, Children = [JsonSerializer.SerializeToElement(1)] },
            new Vp6DreLine { Tipo = "AGREGADOR", Id = 3, Children = [JsonSerializer.SerializeToElement(1)] }] };
        Assert.Equal("SourceOverlap", Assert.Throws<Vp6DreMappingException>(() => new Vp6DreValues(response,
            [Mapping("AGREGADOR", 2), Mapping("AGREGADOR", 3)], 2026)).Code);
    }

    [Fact]
    public void Aggregated_source_alone_is_read_once_and_unmapped_is_null()
    {
        var response = new Vp6DreResponse { Meses = ["2026-01"], Linhas = [Line(1, 10), Line(2, 20)] };
        var values = new Vp6DreValues(response, [Mapping("CONTA", 1), Mapping("CONTA", 2)], 2026);
        Assert.Equal(30m, values.Get(1, "2026-01", "_plan"));
        Assert.Null(values.Get(2, "2026-01", "_plan"));
        Assert.Null(values.Get(1, "2026-01", "_real"));
    }

    [Fact]
    public void Missing_ambiguous_and_cyclic_sources_are_not_silently_ignored()
    {
        Assert.Equal("SourceNotFound", Assert.Throws<Vp6DreMappingException>(() => new Vp6DreValues(
            new() { Meses = [], Linhas = [] }, [Mapping("CONTA", 1)], 2026)).Code);
        Assert.Equal("AmbiguousSource", Assert.Throws<Vp6DreMappingException>(() => new Vp6DreValues(
            new() { Meses = [], Linhas = [Line(1, 1), Line(1, 2)] }, [Mapping("CONTA", 1)], 2026)).Code);
        Assert.Equal("InvalidHierarchy", Assert.Throws<Vp6DreMappingException>(() => new Vp6DreValues(
            new() { Meses = [], Linhas = [new Vp6DreLine { Tipo = "GRUPO", Id = 1,
                Children = [JsonSerializer.SerializeToElement(1)] }] }, [Mapping("GRUPO", 1)], 2026)).Code);
    }

    [Fact]
    public void Unresolvable_reference_and_wrong_year_are_rejected()
    {
        Assert.Equal("AmbiguousReference", Assert.Throws<Vp6DreMappingException>(() => new Vp6DreValues(
            new() { Meses = [], Linhas = [new Vp6DreLine { Tipo = "AGREGADOR", Id = 1,
                Children = [JsonSerializer.SerializeToElement(9)] }] }, [Mapping("AGREGADOR", 1)], 2026)).Code);
        Assert.Throws<Vp6Exception>(() => new Vp6DreValues(new() { Meses = ["2025-01"], Linhas = [] }, [], 2026));
    }

    private static DreStructureDto Structure() => new(20, DreV2Mapper.BindCatalog(new DreV2Fixture().Legacy)
        .Select(b => new DreStructureRowDto(b.Definition.Code, b.Definition.Name, b.Definition.RowType,
            b.Definition.ValueType, b.Definition.DisplayOrder, b.Definition.Level, b.Definition.ParentCode,
            b.ClassificationId.HasValue, new DreRowSourceDto { ClassificationId = b.ClassificationId,
                TotalizerId = b.TotalizerId, SourceType = b.Definition.SourceType, SourceParentTotalizerId = b.ParentTotalizerId })).ToArray());

    [Fact]
    public void Full_mode_calculates_mrp_totals_margins_and_nulls_without_details()
    {
        var structure = Structure();
        var ids = structure.Rows.Where(r => r.Source.ClassificationId.HasValue).Select(r => r.Source.ClassificationId!.Value).Distinct().ToArray();
        var sales = structure.Rows.Single(r => r.Code == "PRODUCT_SALES").Source.ClassificationId!.Value;
        var depreciation = structure.Rows.Single(r => r.Code == "DEPRECIATION_EXPENSE").Source.ClassificationId!.Value;
        var lines = ids.Select(id => Line(id, id == sales ? 100 : id == depreciation ? -10 : 0,
            id == sales ? 120 : id == depreciation ? -20 : 0)).ToList();
        var result = DreVp6Composer.Compose(structure, new Vp6DreValues(new() { Meses = ["2026-01"], Linhas = lines },
            ids.Select(id => Mapping("CONTA", id, id)).ToArray(), 2026), null, 2026);
        var rows = result.Data.Rows.ToDictionary(r => r.Code);
        Assert.Equal(100m, rows["NET_REVENUE"].Values["orcado"]["2026-01"]);
        Assert.Equal(90m, rows["EBIT"].Values["orcado"]["2026-01"]);
        Assert.Equal(100m, rows["EBITDA"].Values["orcado"]["2026-01"]);
        Assert.Equal(10m, rows["EBITDA_DEPRECIATION_ADDBACK"].Values["orcado"]["2026-01"]);
        Assert.Equal(20m, rows["NET_REVENUE"].Values["variacao"]["2026-01"]);
        Assert.Equal(100m, rows["GROSS_MARGIN_PERCENT"].Values["rolling"]["annual-rolling"]);
        Assert.Equal(120m, rows["NET_REVENUE"].Values["rolling"]["annual-rolling"]);
        Assert.All(result.Data.Rows, r => Assert.False(r.Details.Available));
    }

    [Fact]
    public void Mixed_mode_preserves_local_actual_details_and_partial_mapping_nulls()
    {
        var structure = Structure();
        var id = structure.Rows.Single(r => r.Code == "PRODUCT_SALES").Source.ClassificationId!.Value;
        var local = DreV2Mapper.Map(new DreV2Fixture().Legacy, 2026);
        var result = DreVp6Composer.Compose(structure, new Vp6DreValues(new() {
            Meses = ["2026-01"], Linhas = [Line(1, 0, 999999)] }, [Mapping("CONTA", 1, id)], 2026), local, 2026);
        var sales = result.Data.Rows.Single(r => r.Code == "PRODUCT_SALES");
        var original = local.Data.Rows.Single(r => r.Code == "PRODUCT_SALES");
        Assert.Equal(original.Values["realizado"]["2026-01"], sales.Values["realizado"]["2026-01"]);
        Assert.Equal(0m, sales.Values["orcado"]["2026-01"]);
        Assert.Equal(original.Details.Data!["realizado"]["2026-01"], sales.Details.Data!["realizado"]["2026-01"]);
        Assert.False(sales.Details.Data.ContainsKey("orcado"));
        var unmapped = result.Data.Rows.Single(r => r.Code == "MERCHANDISE_SALES");
        Assert.Null(unmapped.Values["orcado"]["2026-01"]);
        Assert.Null(unmapped.Values["variacao"]["2026-01"]);
        Assert.Null(unmapped.Values["orcado"]["annual-rolling"]);
        Assert.NotNull(unmapped.Values["realizado"]["2026-01"]);
    }

    [Fact]
    public void Rolling_uses_zero_actual_then_future_budget_and_keeps_missing_classification_null()
    {
        var structure = Structure();
        var id = structure.Rows.Single(r => r.Code == "PRODUCT_SALES").Source.ClassificationId!.Value;
        var line = Line(1, 10, 0);
        line.Fields["2026-02_plan"] = JsonSerializer.SerializeToElement(20m);
        line.Fields["2026-02_real"] = JsonSerializer.SerializeToElement<decimal?>(null);
        var result = DreVp6Composer.Compose(structure, new Vp6DreValues(new() {
            Meses = ["2026-01", "2026-02"], Linhas = [line] }, [Mapping("CONTA", 1, id)], 2026), null, 2026);
        var row = result.Data.Rows.Single(r => r.Code == "PRODUCT_SALES");
        Assert.Equal(30m, row.Values["orcado"]["annual-rolling"]);
        Assert.Equal(20m, row.Values["rolling"]["annual-rolling"]);
        Assert.Equal(-10m, row.Values["variacao"]["annual-rolling"]);
        Assert.Equal(0m, row.Values["realizado"]["accumulated"]);
        Assert.Null(result.Data.Rows.Single(r => r.Code == "MERCHANDISE_SALES").Values["rolling"]["annual-rolling"]);
    }

    [Fact]
    public void Non_numeric_financial_values_are_rejected_instead_of_coerced()
    {
        var line = Line(1, 0);
        line.Fields["2026-01_plan"] = JsonSerializer.SerializeToElement("100,00");
        var values = new Vp6DreValues(new() { Meses = ["2026-01"], Linhas = [line] }, [Mapping("CONTA", 1)], 2026);
        Assert.Equal(Vp6Error.InvalidResponse, Assert.Throws<Vp6Exception>(() => values.Get(1, "2026-01", "_plan")).Error);
    }

    [Theory]
    [InlineData("mrp")]
    [InlineData("vp6-budget")]
    [InlineData("vp6-full")]
    public void Valid_modes_are_explicit(string source) => Vp6DreReportService.ValidateSource(source);

    [Fact]
    public void Invalid_mode_returns_400() => Assert.Equal(400,
        Assert.Throws<Vp6DreMappingException>(() => Vp6DreReportService.ValidateSource("vp6")).Status);

    [Fact]
    public async Task Report_authorizes_filters_and_does_not_persist_financial_values()
    {
        using var f = new ServiceFixture();
        await f.Configure();
        var result = await f.Report.GetAsync(20, 2026, 7, "vp6-full", default);
        Assert.NotEmpty(result.Data.Rows);
        Assert.Equal(2, f.Client.Query!.Versao);
        Assert.Equal(new DateOnly(2026, 12, 31), f.Client.Query.DataFim);
        Assert.Equal(new long[] { 4, 5 }, f.Client.Query.Filiais);
        Assert.Equal("alpha", f.Client.Schema);
        Assert.False(f.Db.ChangeTracker.HasChanges());
        var calls = f.Client.Calls;
        Assert.Equal(404, (await Assert.ThrowsAsync<Vp6DreMappingException>(() =>
            f.Report.GetAsync(20, 2026, 999, "vp6-full", default))).Status);
        Assert.Equal(calls, f.Client.Calls);
    }

    [Fact]
    public async Task Disabled_empty_and_stale_mapping_do_not_query_financial_values()
    {
        using var f = new ServiceFixture();
        Assert.Equal("NotConfigured", (await Assert.ThrowsAsync<Vp6DreMappingException>(() =>
            f.Report.GetAsync(20, 2026, 7, "vp6-full", default))).Code);
        await f.Configure();
        var integration = await f.Db.AccountPlanVp6Integrations.SingleAsync();
        integration.Enabled = false;
        await f.Db.SaveChangesAsync();
        var calls = f.Client.Calls;
        Assert.Equal("Disabled", (await Assert.ThrowsAsync<Vp6DreMappingException>(() =>
            f.Report.GetAsync(20, 2026, 7, "vp6-full", default))).Code);
        integration.Enabled = true;
        integration.SchemaName = "changed";
        await f.Db.SaveChangesAsync();
        Assert.Equal("ContextChanged", (await Assert.ThrowsAsync<Vp6DreMappingException>(() =>
            f.Report.GetAsync(20, 2026, 7, "vp6-full", default))).Code);
        Assert.Equal(calls, f.Client.Calls);
    }

    [Fact]
    public async Task Configuration_change_during_http_is_rejected()
    {
        using var f = new ServiceFixture();
        await f.Configure();
        f.Client.OnDre = async () => {
            var mapping = await f.Db.Vp6DreMappings.SingleAsync();
            mapping.Revision = Guid.NewGuid();
            await f.Db.SaveChangesAsync();
        };
        Assert.Equal("Conflict", (await Assert.ThrowsAsync<Vp6DreMappingException>(() =>
            f.Report.GetAsync(20, 2026, 7, "vp6-full", default))).Code);
    }

    [Fact]
    public async Task Controller_exposes_overlap_and_upstream_failure_without_fallback()
    {
        using var f = new ServiceFixture();
        await f.Configure();
        var controller = new DreV2Controller(null!) { ControllerContext = new ControllerContext {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("userId", "7")], "test")) } } };
        f.Client.Failure = new Vp6DreMappingException(409, "SourceOverlap", "Origens sobrepostas.");
        var conflict = Assert.IsType<ObjectResult>(await controller.Get(20, 2026, default, f.Report, "vp6-full"));
        Assert.Equal(409, conflict.StatusCode);
        Assert.Equal("Vp6DreMappingSourceOverlap", Assert.IsType<ProblemDetails>(conflict.Value).Extensions["code"]);
        f.Client.Failure = new Vp6Exception(Vp6Error.Timeout);
        Assert.Equal(504, Assert.IsType<ObjectResult>(await controller.Get(20, 2026, default, f.Report, "vp6-full")).StatusCode);
        f.Client.Failure = null;
        var details = await f.Report.GetDetailsAsync(20, 2026, 7, "vp6-full", "PRODUCT_SALES", "orcado", "2026-01", default);
        Assert.Empty(details.Data.Entries);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Missing_destinations_warn_without_blocking_the_report(bool destinationExists, bool keepValidMapping)
    {
        using var f = new ServiceFixture();
        await f.Configure();
        if (destinationExists)
            f.Db.AccountPlanClassification.Add(new AccountPlanClassification {
                Id = 99999, AccountPlanId = 20, Name = "Destino fora da estrutura V2",
                TypeClassification = ETypeClassification.DRE });
        if (!keepValidMapping)
            f.Db.Vp6DreMappingItems.RemoveRange(await f.Db.Vp6DreMappingItems.ToListAsync());
        f.Db.Vp6DreMappingItems.Add(new Vp6DreMappingItem {
            Id = Guid.NewGuid(), AccountPlanId = 20, SourceType = "CONTA", SourceId = 99999,
            DestinationClassificationId = 99999 });
        await f.Db.SaveChangesAsync();

        var result = await f.Report.GetAsync(20, 2026, 7, "vp6-full", default);

        Assert.NotEmpty(result.Data.Rows);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(destinationExists ? "Vp6DreMappingUnsupportedDestination" : "Vp6DreMappingDestinationChanged", warning.Code);
        Assert.Equal(99999, warning.DestinationClassificationId);
        var sales = result.Data.Rows.Single(r => r.Code == "PRODUCT_SALES");
        Assert.Equal(keepValidMapping ? 100m : (decimal?)null, sales.Values["orcado"]["2026-01"]);
        Assert.Equal(keepValidMapping ? 120m : (decimal?)null, sales.Values["realizado"]["2026-01"]);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    [Theory]
    [InlineData(120, 100)]
    [InlineData(null, null)]
    public async Task Custom_revenue_rolls_up_only_mapped_accounts_and_preserves_missing_actuals(int? actual, int? net)
    {
        using var f = new ServiceFixture();
        await f.Configure();
        var parent = await f.Db.TotalizerClassification.SingleAsync(t => t.Name == "Receita Operacional Bruta");
        f.Db.AccountPlanClassification.Add(new AccountPlanClassification {
            Id = 12203, AccountPlanId = 20, Name = "Veículos Novos", TotalizerClassificationId = parent.Id,
            TypeClassification = ETypeClassification.DRE });
        var taxes = await f.Db.AccountPlanClassification.SingleAsync(c => c.Name == "(-) Impostos e Contribuições");
        var mapping = await f.Db.Vp6DreMappingItems.SingleAsync();
        mapping.DestinationClassificationId = taxes.Id;
        f.Db.Vp6DreMappingItems.Add(new Vp6DreMappingItem {
            Id = Guid.NewGuid(), AccountPlanId = 20, SourceType = "SUBGRUPO", SourceId = 28,
            DestinationClassificationId = 12203 });
        await f.Db.SaveChangesAsync();
        f.Client.Lines = [Line(1, -10, -20), new Vp6DreLine {
            Tipo = "SUBGRUPO", Id = 28, Fields = Line(28, 100, actual).Fields }];

        var result = await f.Report.GetAsync(20, 2026, 7, "vp6-full", default);
        Assert.Empty(result.Warnings);
        var rows = result.Data.Rows.ToDictionary(r => r.Code);
        var vehicles = rows["CLASSIFICATION_12203"];
        Assert.Equal("GROSS_REVENUE", vehicles.ParentCode);
        Assert.Equal("Veículos Novos", vehicles.Name);
        Assert.Equal((decimal?)actual, vehicles.Values["realizado"]["2026-01"]);
        Assert.Null(rows["PRODUCT_SALES"].Values["realizado"]["2026-01"]);
        Assert.Equal(90m, rows["NET_INCOME"].Values["orcado"]["2026-01"]);
        Assert.Equal((decimal?)net, rows["NET_REVENUE"].Values["realizado"]["2026-01"]);
        Assert.Equal((decimal?)net, rows["NET_INCOME"].Values["realizado"]["accumulated"]);
        Assert.Equal((decimal?)net, rows["NET_INCOME"].Values["rolling"]["annual-rolling"]);
        Assert.Equal((decimal?)net - 90m, rows["NET_INCOME"].Values["variacao"]["2026-01"]);
    }

    [Fact]
    public async Task Opted_in_vp6_service_applies_layout_and_preserves_unknown_balances()
    {
        using var f = new ServiceFixture(true);
        await f.Configure();
        var result = await f.Report.GetAsync(20, 2026, 7, "vp6-full", default);
        var group = Assert.Single(result.Data.Rows, r => r.Code == DreOperatingResultsLayout.GroupCode);
        Assert.Null(group.Values["orcado"]["2026-01"]);
        Assert.Equal(3, result.Data.Rows.Count(r => r.ParentCode == group.Code));
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Profile_preserves_vp6_full_and_mixed_calculations(bool mixed)
    {
        var structure = Structure();
        var ids = structure.Rows.Where(r => r.Source.ClassificationId.HasValue).Select(r => r.Source.ClassificationId!.Value).Distinct().ToArray();
        var other = structure.Rows.Single(r => r.Code == "OTHER_OPERATING_RESULTS").Source.ClassificationId!.Value;
        var sales = structure.Rows.Single(r => r.Code == "PRODUCT_SALES").Source.ClassificationId!.Value;
        var lines = ids.Select(id => Line(id, id == sales ? 100m : id == other ? -10m : 0m,
            id == sales ? 120m : id == other ? -20m : 0m)).ToList();
        var values = new Vp6DreValues(new() { Meses = ["2026-01"], Linhas = lines },
            ids.Select(id => Mapping("CONTA", id, id)).ToArray(), 2026);
        var full = DreVp6Composer.Compose(structure, values, null, 2026);
        var original = mixed ? DreVp6Composer.Compose(structure, values, full, 2026) : full;
        var result = DreOperatingResultsLayout.Apply(original);
        foreach (var row in original.Data.Rows)
            Assert.Equal(JsonSerializer.Serialize(row.Values), JsonSerializer.Serialize(result.Data.Rows.Single(r => r.Code == row.Code).Values));
        Assert.Equal(-20m, result.Data.Rows.Single(r => r.Code == DreOperatingResultsLayout.GroupCode).Values["rolling"]["annual-rolling"]);
    }

    [Fact]
    public async Task Mrp_and_mixed_use_the_same_custom_account_and_distinguish_unmatched_from_zero()
    {
        using var f = new ServiceFixture();
        await f.Configure();
        var parent = await f.Db.TotalizerClassification.SingleAsync(t => t.Name == "Receita Operacional Bruta");
        f.Db.AccountPlanClassification.Add(new AccountPlanClassification {
            Id = 12203, AccountPlanId = 20, Name = "Veículos Novos", TotalizerClassificationId = parent.Id,
            TypeClassification = ETypeClassification.DRE });
        (await f.Db.Vp6DreMappingItems.SingleAsync()).DestinationClassificationId = 12203;
        const string code = "3.1.1.001";
        var entry = new BalanceteDataModel { Name = "Veículos", CostCenter = code, Credit = 170, Debit = 20 };
        f.Db.Balancete.Add(new BalanceteModel { AccountPlansId = 20, DateMonth = (EMonth)1,
            DateYear = 2026, BalancetesData = [entry] });
        await f.Db.SaveChangesAsync();
        Task<DreV2Response> Mixed() => f.Report.GetAsync(20, 2026, 7, "vp6-budget", default);
        Task<DreV2Response> Local() => f.Mrp.GetAsync(20, 2026, default);
        foreach (var report in new[] { await Local(), await Mixed() })
            Assert.Equal("MrpDreNoMatchedAccounts", Assert.Single(report.Warnings).Code);

        f.Db.BalanceteDataAccountPlanClassification.Add(new() { AccountPlanClassificationId = 12203, CostCenter = code });
        await f.Db.SaveChangesAsync();
        var mixed = await Mixed();
        foreach (var report in new[] { await Local(), mixed })
        {
            Assert.Empty(report.Warnings);
            var rows = report.Data.Rows.ToDictionary(r => r.Code);
            var vehicles = rows["CLASSIFICATION_12203"];
            Assert.Equal(150m, vehicles.Values["realizado"]["2026-01"]);
            Assert.Single(vehicles.Details.Data!["realizado"]["2026-01"]);
            Assert.Equal(150m, rows["GROSS_REVENUE"].Values["realizado"]["accumulated"]);
            Assert.Equal(150m, rows["NET_INCOME"].Values["realizado"]["2026-01"]);
        }
        Assert.Equal(50m, mixed.Data.Rows.Single(r => r.Code == "CLASSIFICATION_12203").Values["variacao"]["2026-01"]);
        entry.Credit = entry.Debit;
        await f.Db.SaveChangesAsync();
        Assert.Empty((await Local()).Warnings);
    }

    private sealed class ServiceFixture : IDisposable
    {
        public CoreServiceDbContext Db { get; } = new(new DbContextOptionsBuilder<CoreServiceDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public FakeClient Client { get; } = new();
        public Vp6DreMappingService Mappings { get; }
        public Vp6DreReportService Report { get; }
        public DreV2Service Mrp { get; }
        private readonly int destination;
        public ServiceFixture(bool enableLayout = false)
        {
            Db.Groups.Add(new GroupModel { Id = 10, Name = "Group", BusinessEntityId = 1 });
            Db.Companies.Add(new CompanyModel { Id = 20, Name = "Company", GroupId = 10, BusinessEntityId = 1 });
            Db.AccountPlans.Add(new AccountPlansModel { Id = 20, GroupId = 10, CompanyId = 20 });
            Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, PermissionId = 1 });
            Db.AccountPlanVp6Integrations.Add(new AccountPlanVp6Integration { AccountPlanId = 20, SchemaName = "alpha", Enabled = true, BranchIds = [4, 5] });
            foreach (var totalizer in new DreV2Fixture().Legacy.Realizado.Months[0].Totalizer)
            {
                Db.TotalizerClassification.Add(new TotalizerClassificationModel { Id = totalizer.Id, AccountPlanId = 20, Name = totalizer.Name, TypeOrder = 11 });
                foreach (var item in totalizer.Classifications)
                {
                    if (totalizer.Name == "(-) Despesas Operacionais" && item.Name == "Despesas com Depreciação") continue;
                    Db.AccountPlanClassification.Add(new AccountPlanClassification { Id = item.Id, AccountPlanId = 20,
                        Name = item.Name, TypeOrder = item.TypeOrder, TypeClassification = ETypeClassification.DRE, TotalizerClassificationId = totalizer.Id });
                    if (item.Name == "Vendas de Produtos") destination = item.Id;
                }
            }
            Db.SaveChanges();
            var repository = new AccountPlanVp6IntegrationRepository(Db);
            var access = new AccountPlanAccessRepository(Db);
            Mappings = new(Db, access, new Vp6DreStructureService(repository, Client), TimeProvider.System);
            var layouts = new DreLayoutProfileService(Db, Microsoft.Extensions.Options.Options.Create(new DreLayoutOptions {
                OtherOperatingResultsV2 = enableLayout ? [new() { GroupId = 10, AccountPlanId = 20 }] : [] }));
            var classification = new ClassificationService(null!, null!, new(Db), null!, new(Db), new(Db),
                new(Db), null!, null!, null!, null!, null!, new(Db), new(Db), null!);
            Mrp = new(classification, layouts);
            Report = new(Mappings, repository, new DreStructureService(Db, access, layouts), Client, classification, layouts);
        }
        public async Task Configure()
        {
            var state = await Mappings.GetAsync(20, 7, default);
            await Mappings.SaveAsync(20, 7, new Vp6DreMappingRequest { ContextKey = state.ContextKey, Versao = 2,
                Items = [new("CONTA", 1, destination)] }, default);
        }
        public void Dispose() => Db.Dispose();
    }

    private sealed class FakeClient : IVp6Client
    {
        public int Calls { get; private set; }
        public string? Schema { get; private set; }
        public Vp6DreQuery? Query { get; private set; }
        public Func<Task>? OnDre { get; set; }
        public Exception? Failure { get; set; }
        public List<Vp6DreLine> Lines { get; set; } = [Line(1, 100, 120)];
        public async Task<Vp6DreResponse> GetDreAsync(string schema, Vp6DreQuery query, CancellationToken cancellationToken = default)
        {
            Calls++; Schema = schema; Query = query;
            if (Failure is not null) throw Failure;
            if (OnDre is not null) await OnDre();
            return new() { Meses = ["2026-01"], Linhas = Lines };
        }
        public Task<IReadOnlyList<Vp6Organization>> GetOrganizationsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6Version>> GetVersionsAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6Branch>> GetBranchesAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Vp6BranchPage> GetBranchesPageAsync(string schema, int page = 1, int pageSize = 1000, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6CostCenter>> GetCostCentersAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
