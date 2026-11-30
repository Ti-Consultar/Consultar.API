using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using _3_Domain._1_Entities;
using _3_Domain._2_Enum_s;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using Microsoft.EntityFrameworkCore;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class Vp6DreMappingService(CoreServiceDbContext db, AccountPlanAccessRepository access,
    Vp6DreStructureService structure, TimeProvider clock)
{
    private static Vp6DreMappingException Error(int status, string code, string message) => new(status, code, message);

    private async Task Authorize(int plan, int user, bool edit, CancellationToken ct)
    {
        if (plan <= 0) throw Error(400, "InvalidRequest", "accountPlanId deve ser positivo.");
        var permission = user <= 0 ? AccountPlanAccess.None : await access.GetAccessAsync(plan, user, ct);
        if (permission == AccountPlanAccess.None) throw Error(404, "NotFound", "Plano não encontrado.");
        if (edit && permission != AccountPlanAccess.Edit) throw Error(403, "Forbidden", "Sem permissão de edição do plano.");
    }

    private async Task<AccountPlanVp6Integration> Integration(int plan, CancellationToken ct) =>
        await db.AccountPlanVp6Integrations.AsNoTracking().SingleOrDefaultAsync(x => x.AccountPlanId == plan, ct)
        ?? throw Error(409, "NotConfigured", "Configure a integração VP6 antes do De/Para.");

    private static string Key(AccountPlanVp6Integration integration) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { integration.SchemaName,
            BranchIds = integration.BranchIds.Distinct().OrderBy(x => x).ToArray() }))));

    public async Task<IReadOnlyList<Vp6DreMappingDestinationDto>> DestinationsAsync(int plan, int user, CancellationToken ct)
    {
        await Authorize(plan, user, false, ct);
        return await db.AccountPlanClassification.AsNoTracking()
            .Where(c => c.AccountPlanId == plan && c.TypeClassification == ETypeClassification.DRE)
            .OrderBy(c => c.TypeOrder).ThenBy(c => c.Id)
            .Select(c => new Vp6DreMappingDestinationDto(c.Id, c.Name, c.TypeOrder, c.TotalizerClassificationId,
                c.TotalizerClassification != null && c.TotalizerClassification.AccountPlanId == plan ? c.TotalizerClassification.Name : null))
            .ToArrayAsync(ct);
    }

    public async Task<Vp6DreMappingDto> GetAsync(int plan, int user, CancellationToken ct)
    {
        await Authorize(plan, user, false, ct);
        var integration = await Integration(plan, ct);
        var mapping = await db.Vp6DreMappings.AsNoTracking().SingleOrDefaultAsync(x => x.AccountPlanId == plan, ct);
        var destinations = (await DestinationsAsync(plan, user, ct)).ToDictionary(x => x.Id);
        var items = await db.Vp6DreMappingItems.AsNoTracking().Where(x => x.AccountPlanId == plan)
            .OrderBy(x => x.SourceType).ThenBy(x => x.SourceId).ToArrayAsync(ct);
        return new(plan, Key(integration), mapping is not null && mapping.ContextKey != Key(integration), integration.Enabled,
            mapping?.Revision, mapping?.Versao, mapping?.Visao, mapping?.UpdatedAt, mapping?.UpdatedByUserId,
            items.Select(x => new Vp6DreMappingItemDto(x.Id, x.SourceType, x.SourceId, x.SourceName, x.SourceCode,
                x.DestinationClassificationId, destinations.GetValueOrDefault(x.DestinationClassificationId)?.Name,
                destinations.ContainsKey(x.DestinationClassificationId))).ToArray());
    }

    private async Task CheckSnapshot(int plan, Vp6DreMappingRequest request, CancellationToken ct)
    {
        var integration = await Integration(plan, ct);
        if (!integration.Enabled) throw Error(409, "Disabled", "Integração VP6 desabilitada.");
        if (Key(integration) != request.ContextKey) throw Error(409, "ContextChanged", "Tenant ou filiais alterados. Recarregue a configuração.");
        var revision = await db.Vp6DreMappings.AsNoTracking().Where(x => x.AccountPlanId == plan)
            .Select(x => (Guid?)x.Revision).SingleOrDefaultAsync(ct);
        if (revision != request.ExpectedRevision) throw Error(409, "Conflict", "De/Para alterado por outra sessão. Recarregue antes de salvar.");
    }

    private async Task<(Vp6DreMappingValidationDto Validation, Dictionary<(string, long), Vp6DreStructureNodeDto> Sources)> Validate(
        int plan, int user, Vp6DreMappingRequest request, CancellationToken ct)
    {
        await Authorize(plan, user, true, ct);
        if (request.Items is null || request.Items.Count > 10000 || request.Items.Any(x => x is null) ||
            request.Versao <= 0 || string.IsNullOrWhiteSpace(request.Visao) || request.Visao.Length > 100 ||
            request.Visao.Any(char.IsControl) || request.DataInicio.HasValue != request.DataFim.HasValue || request.DataFim < request.DataInicio)
            throw Error(400, "InvalidRequest", "Informe parâmetros válidos e no máximo 10000 vínculos.");
        await CheckSnapshot(plan, request, ct);
        var issues = new List<Vp6DreMappingIssue>();
        var seen = new HashSet<(string, long)>();
        var destinations = (await DestinationsAsync(plan, user, ct)).Select(x => x.Id).ToHashSet();
        for (var i = 0; i < request.Items.Count; i++)
        {
            var item = request.Items[i];
            if (item.SourceType is not ("CONTA" or "GRUPO" or "SUBGRUPO" or "AGREGADOR" or "INDICADOR") || item.SourceId <= 0)
                issues.Add(new("InvalidSource", "Selecione uma conta, grupo, subgrupo, agregador ou indicador VP6 com ID positivo.", i));
            if (!seen.Add((item.SourceType, item.SourceId))) issues.Add(new("DuplicateSource", "Uma origem só pode ter um destino.", i));
            if (!destinations.Contains(item.DestinationClassificationId))
                issues.Add(new("InvalidDestination", "Selecione uma classificação DRE do plano autorizado.", i));
        }
        var sources = new Dictionary<(string, long), Vp6DreStructureNodeDto>();
        if (issues.Count == 0 && request.Items.Count > 0)
        {
            var tree = await structure.GetAsync(plan, user, versao: request.Versao, visao: request.Visao, incluirContas: true,
                ct: ct, dataInicio: request.DataInicio, dataFim: request.DataFim);
            var nodes = Flatten(tree.Groups.Concat(tree.CalculatedNodes).Concat(tree.OtherNodes))
                .Where(n => n.Id.HasValue).GroupBy(n => (n.Type, n.Id!.Value)).ToDictionary(g => g.Key, g => g.ToArray());
            for (var i = 0; i < request.Items.Count; i++)
            {
                var key = (request.Items[i].SourceType, request.Items[i].SourceId);
                if (!nodes.TryGetValue(key, out var matches)) issues.Add(new("SourceNotFound", "Origem não encontrada na estrutura VP6 consultada.", i));
                else if (matches.Length != 1) issues.Add(new("AmbiguousSource", "O tipo e ID da origem aparecem mais de uma vez na estrutura VP6.", i));
                else if (matches[0].Type == "CONTA" && (matches[0].Children.Count != 0 || matches[0].ReferenceIds.Count != 0))
                    issues.Add(new("NonLeafSource", "Selecione uma conta analítica sem descendentes.", i));
                else if (matches[0].Name?.Length > 500 || matches[0].Code?.Length > 200)
                    issues.Add(new("InvalidSourceMetadata", "Metadados da origem excedem os limites suportados.", i));
                else sources[key] = matches[0];
            }
        }
        return (new(issues.Count == 0, issues), sources);
    }

    private static IEnumerable<Vp6DreStructureNodeDto> Flatten(IEnumerable<Vp6DreStructureNodeDto> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    public async Task<Vp6DreMappingValidationDto> ValidateAsync(int plan, int user, Vp6DreMappingRequest request, CancellationToken ct) =>
        (await Validate(plan, user, request, ct)).Validation;

    public async Task<Vp6DreMappingDto> SaveAsync(int plan, int user, Vp6DreMappingRequest request, CancellationToken ct)
    {
        var validated = await Validate(plan, user, request, ct);
        if (!validated.Validation.Valid) throw new Vp6DreMappingValidationException(validated.Validation);
        // HTTP validation precedes the transaction. Recheck permissions, integration and revision inside it.
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        try
        {
            await Authorize(plan, user, true, ct);
            await CheckSnapshot(plan, request, ct);
            var destinationIds = await db.AccountPlanClassification.AsNoTracking()
                .Where(c => c.AccountPlanId == plan && c.TypeClassification == ETypeClassification.DRE)
                .Select(c => c.Id).ToArrayAsync(ct);
            if (request.Items.Any(x => !destinationIds.Contains(x.DestinationClassificationId)))
                throw Error(409, "DestinationChanged", "Uma classificação foi alterada. Recarregue os destinos.");
            var mapping = await db.Vp6DreMappings.SingleOrDefaultAsync(x => x.AccountPlanId == plan, ct);
            if (mapping is null) { mapping = new Vp6DreMapping { AccountPlanId = plan }; db.Vp6DreMappings.Add(mapping); }
            mapping.Revision = Guid.NewGuid();
            mapping.ContextKey = request.ContextKey;
            mapping.Versao = request.Versao;
            mapping.Visao = request.Visao;
            mapping.UpdatedAt = clock.GetUtcNow();
            mapping.UpdatedByUserId = user;
            var previous = await db.Vp6DreMappingItems.Where(x => x.AccountPlanId == plan).ToArrayAsync(ct);
            db.Vp6DreMappingItems.RemoveRange(previous);
            await db.SaveChangesAsync(ct); // Delete old unique keys before inserting the replacement set.
            db.Vp6DreMappingItems.AddRange(request.Items.Select(x => new Vp6DreMappingItem
            {
                Id = Guid.NewGuid(), AccountPlanId = plan, SourceType = x.SourceType, SourceId = x.SourceId,
                SourceName = validated.Sources[(x.SourceType, x.SourceId)].Name, SourceCode = validated.Sources[(x.SourceType, x.SourceId)].Code,
                DestinationClassificationId = x.DestinationClassificationId
            }));
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException) { throw Error(409, "Conflict", "Conflito ao salvar De/Para. Recarregue e tente novamente."); }
        finally
        {
            foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Entity is Vp6DreMapping or Vp6DreMappingItem).ToArray())
                entry.State = EntityState.Detached;
        }
        return await GetAsync(plan, user, ct);
    }
}

public sealed class Vp6DreMappingValidationException(Vp6DreMappingValidationDto validation) : Exception
{
    public Vp6DreMappingValidationDto Validation { get; } = validation;
}
