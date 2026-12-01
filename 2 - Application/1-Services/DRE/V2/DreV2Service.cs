using _2___Application._2_Dto_s.DRE.V2;

namespace _2___Application._1_Services.DRE.V2;

public sealed class DreV2Service
{
    private readonly ClassificationService _classificationService;
    private readonly DreLayoutProfileService _layouts;

    public DreV2Service(ClassificationService classificationService, DreLayoutProfileService layouts)
    {
        _classificationService = classificationService;
        _layouts = layouts;
    }

    public async Task<DreV2Response> GetAsync(
        int accountPlanId,
        int year,
        CancellationToken cancellationToken)
    {
        ValidateRequest(accountPlanId, year);
        cancellationToken.ThrowIfCancellationRequested();

        var legacy = await _classificationService
            .GetDreComparativeLegacyResultAsync(accountPlanId, year, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        return await _layouts.ApplyAsync(accountPlanId, DreV2Mapper.Map(legacy, year), cancellationToken);
    }

    public async Task<DreRowDetailsV2Response> GetDetailsAsync(
        int accountPlanId,
        int year,
        string rowCode,
        string scenario,
        string period,
        CancellationToken cancellationToken)
    {
        ValidateRequest(accountPlanId, year);
        if (string.IsNullOrWhiteSpace(rowCode))
            throw new ArgumentException("rowCode é obrigatório.", nameof(rowCode));
        if (string.IsNullOrWhiteSpace(scenario))
            throw new ArgumentException("scenario é obrigatório.", nameof(scenario));
        if (string.IsNullOrWhiteSpace(period))
            throw new ArgumentException("period é obrigatório.", nameof(period));

        cancellationToken.ThrowIfCancellationRequested();
        if ((rowCode == DreOperatingResultsLayout.GroupCode || rowCode == "OPERATING_EXPENSES") &&
            await _layouts.IsEnabledAsync(accountPlanId, cancellationToken))
        {
            var report = await GetAsync(accountPlanId, year, cancellationToken);
            var row = report.Data.Rows.SingleOrDefault(r => r.Code == rowCode);
            var selectedPeriod = report.Data.Periods.SingleOrDefault(p => p.Key == period);
            if (row is null || selectedPeriod is null || !selectedPeriod.Columns.Any(c => c.Key == scenario))
                throw new KeyNotFoundException("Linha, cenário ou período não encontrado.");
            return new DreRowDetailsV2Response { Data = new DreRowDetailsV2DataDto {
                RowCode = rowCode, Scenario = scenario, Period = period,
                Entries = row.Details.Data?.GetValueOrDefault(scenario)?.GetValueOrDefault(period) ?? [] } };
        }
        var legacy = await _classificationService
            .GetDreComparativeLegacyResultAsync(accountPlanId, year, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        return DreV2Mapper.MapDetails(legacy, year, rowCode, scenario, period);
    }

    private static void ValidateRequest(int accountPlanId, int year)
    {
        if (accountPlanId <= 0)
            throw new ArgumentException("accountPlanId deve ser maior que zero.", nameof(accountPlanId));
        if (year <= 0)
            throw new ArgumentException("year deve ser maior que zero.", nameof(year));
    }
}
