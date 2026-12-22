using _2___Application._2_Dto_s.DRE.V2;
using _2___Application._2_Dto_s.TotalizerClassification;
using _3_Domain._2_Enum_s;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using Microsoft.EntityFrameworkCore;

namespace _2___Application._1_Services.DRE.V2;

public sealed record DreStructureRowDto(string Code, string Name, string RowType, string ValueType,
    int DisplayOrder, int Level, string? ParentCode, bool CanMap, DreRowSourceDto Source);
public sealed record DreStructureDto(int AccountPlanId, IReadOnlyList<DreStructureRowDto> Rows);

public sealed class DreStructureService(CoreServiceDbContext context, AccountPlanAccessRepository access, DreLayoutProfileService layouts)
{
    public async Task<DreStructureDto> GetAsync(int accountPlanId, int userId, CancellationToken ct = default)
    {
        var structure = await GetDefaultAsync(accountPlanId, userId, ct);
        return await layouts.IsEnabledAsync(accountPlanId, ct) ? DreOperatingResultsLayout.Apply(structure) : structure;
    }

    // Financial composers must use the original hierarchy; presentation is applied only after calculation.
    internal async Task<DreStructureDto> GetDefaultAsync(int accountPlanId, int userId, CancellationToken ct = default,
        IReadOnlySet<int>? mappedDestinations = null)
    {
        if (accountPlanId <= 0) throw new ArgumentException("accountPlanId deve ser maior que zero.");
        if (userId <= 0 || await access.GetAccessAsync(accountPlanId, userId, ct) == AccountPlanAccess.None)
            throw new KeyNotFoundException("Plano não encontrado.");

        // Same DRE totalizer interval and classification type used by the financial report.
        // No balances, transactions, budgets, period or integration configuration are read.
        var totalizers = await context.TotalizerClassification.AsNoTracking()
            .Where(t => t.AccountPlanId == accountPlanId && t.TypeOrder >= 11 && t.TypeOrder <= 30)
            .OrderBy(t => t.TypeOrder).ThenBy(t => t.Id)
            .Select(t => new TotalizerParentRespone
            {
                Id = t.Id, Name = t.Name, TypeOrder = t.TypeOrder,
                Classifications = new List<ClassificationRespone>()
            }).ToListAsync(ct);
        var classifications = await context.AccountPlanClassification.AsNoTracking()
            .Where(c => c.AccountPlanId == accountPlanId && c.TypeClassification == ETypeClassification.DRE)
            .OrderBy(c => c.TypeOrder).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.TypeOrder, c.TotalizerClassificationId }).ToListAsync(ct);
        foreach (var totalizer in totalizers)
            totalizer.Classifications = classifications.Where(c => c.TotalizerClassificationId == totalizer.Id)
                .Select(c => new ClassificationRespone { Id = c.Id, Name = c.Name, TypeOrder = c.TypeOrder }).ToList();

        if (totalizers.GroupBy(t => t.Name, StringComparer.Ordinal).Any(g => g.Count() > 1) ||
            totalizers.Any(t => t.Classifications.GroupBy(c => c.Name, StringComparer.Ordinal).Any(g => g.Count() > 1)))
            throw new DreV2MappingException("Metadados DRE ambíguos no plano.");

        // The report reuses the depreciation classification from the EBITDA adjustment
        // under operating expenses. Preserve that structural alias without running calculations.
        var depreciation = DreRowCatalog.All.Single(d => d.Code == "DEPRECIATION_EXPENSE");
        var adjustment = DreRowCatalog.All.Single(d => d.Code == "EBITDA_DEPRECIATION_ADDBACK");
        var operating = totalizers.SingleOrDefault(t => t.Name == depreciation.LegacyParentTotalizerName);
        var addback = totalizers.SingleOrDefault(t => t.Name == adjustment.LegacyParentTotalizerName)?
            .Classifications.SingleOrDefault(c => c.Name == adjustment.LegacySourceName);
        if (operating is not null && addback is not null && !operating.Classifications.Any(c => c.Name == depreciation.LegacySourceName))
            operating.Classifications.Add(addback);

        var rows = DreV2Mapper.BindStructure(totalizers, mappedDestinations)
            .Select(b => new DreStructureRowDto(b.Definition.Code, b.Definition.Name, b.Definition.RowType,
                b.Definition.ValueType, b.Definition.DisplayOrder, b.Definition.Level, b.Definition.ParentCode,
                b.ClassificationId.HasValue && b.Definition.RowType != "adjustment",
                new DreRowSourceDto { SourceType = b.Definition.SourceType, TotalizerId = b.TotalizerId,
                    ClassificationId = b.ClassificationId, SourceParentTotalizerId = b.ParentTotalizerId })).ToArray();
        return new(accountPlanId, rows);
    }
}
