using _2___Application._1_Services.DRE.V2;
using _2___Application._2_Dto_s.DRE.V2;
using _2___Application._2_Dto_s.TotalizerClassification;
using _4_InfraData._1_Repositories;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class Vp6DreReportService(Vp6DreMappingService mappings, AccountPlanVp6IntegrationRepository integrations,
    DreStructureService structures, IVp6Client client, ClassificationService classification, DreLayoutProfileService layouts)
{
    public static void ValidateSource(string source)
    {
        if (source is not ("mrp" or "vp6-budget" or "vp6-full"))
            throw new Vp6DreMappingException(400, "InvalidSourceMode", "source deve ser mrp, vp6-budget ou vp6-full.");
    }

    public async Task<DreV2Response> GetAsync(int plan, int year, int user, string source, CancellationToken ct)
    {
        ValidateSource(source);
        if (year is < 1 or > 9999 || plan <= 0)
            throw new Vp6DreMappingException(400, "InvalidRequest", "Informe plano e ano válidos.");
        var mapping = await mappings.GetAsync(plan, user, ct); // Authorizes before querying VP6.
        Check(mapping);
        var structure = await structures.GetDefaultAsync(plan, user, ct,
            source == "vp6-budget" ? null : mapping.Items.Where(i => i.DestinationAvailable)
                .Select(i => i.DestinationClassificationId).ToHashSet());
        var boundIds = structure.Rows.Where(r => r.Source.ClassificationId.HasValue).Select(r => r.Source.ClassificationId!.Value).ToHashSet();
        var warnings = mapping.Items
            .Where(i => !i.DestinationAvailable || !boundIds.Contains(i.DestinationClassificationId))
            .Select(i => new DreV2WarningDto(
                i.DestinationAvailable ? "Vp6DreMappingUnsupportedDestination" : "Vp6DreMappingDestinationChanged",
                $"O destino {i.DestinationClassificationId} do De/Para não está disponível na DRE V2. Revise o de/para em Verificar integração. Os vínculos desse destino foram desconsiderados.",
                i.DestinationClassificationId))
            .Distinct().ToArray();
        var validItems = mapping.Items
            .Where(i => i.DestinationAvailable && boundIds.Contains(i.DestinationClassificationId)).ToArray();
        var integration = await integrations.GetAsync(plan, ct);
        if (integration is null || !integration.Enabled)
            throw new Vp6DreMappingException(409, "Disabled", "A integração VP6 está desabilitada.");
        var response = await client.GetDreAsync(integration.SchemaName,
            new Vp6DreQuery(mapping.Versao!.Value, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), mapping.Visao!, true)
            { Filiais = integration.BranchIds, IncluirAnoAnterior = false }, ct);
        var values = new Vp6DreValues(response, validItems, year);
        var current = await mappings.GetAsync(plan, user, ct);
        Check(current);
        if (current.Revision != mapping.Revision || current.ContextKey != mapping.ContextKey)
            throw new Vp6DreMappingException(409, "Conflict", "A configuração VP6 mudou durante a consulta. Recarregue a DRE.");
        DreV2Response? actual = null;
        if (source == "vp6-budget")
            actual = DreV2Mapper.Map(new PainelBalancoComparativoResponse {
                Realizado = await classification.GetDreRealizedLegacyResultAsync(plan, year, ct) }, year);
        var report = DreVp6Composer.Compose(structure, values, actual, year);
        return await layouts.ApplyAsync(plan, new DreV2Response { Data = report.Data,
            Warnings = [.. warnings, .. actual?.Warnings ?? []] }, ct);
    }

    private static void Check(Vp6DreMappingDto mapping)
    {
        if (!mapping.IntegrationEnabled) throw new Vp6DreMappingException(409, "Disabled", "A integração VP6 está desabilitada.");
        if (mapping.ContextChanged) throw new Vp6DreMappingException(409, "ContextChanged", "Revise o De/Para após alterar tenant ou filiais.");
        if (mapping.Items.Count == 0 || mapping.Versao is null or <= 0 || string.IsNullOrWhiteSpace(mapping.Visao))
            throw new Vp6DreMappingException(409, "NotConfigured", "Configure o De/Para antes de consultar valores VP6.");
    }

    public async Task<DreRowDetailsV2Response> GetDetailsAsync(int plan, int year, int user, string source,
        string rowCode, string scenario, string period, CancellationToken ct)
    {
        var report = await GetAsync(plan, year, user, source, ct);
        var row = report.Data.Rows.SingleOrDefault(r => r.Code == rowCode);
        var selectedPeriod = report.Data.Periods.SingleOrDefault(p => p.Key == period);
        if (row is null || selectedPeriod is null || !selectedPeriod.Columns.Any(c => c.Key == scenario))
            throw new KeyNotFoundException("Linha, cenário ou período não encontrado.");
        var entries = row.Details.Data?.GetValueOrDefault(scenario)?.GetValueOrDefault(period) ?? [];
        return new DreRowDetailsV2Response { Data = new DreRowDetailsV2DataDto {
            RowCode = rowCode, Scenario = scenario, Period = period, Entries = entries } };
    }
}
