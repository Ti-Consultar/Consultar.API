using _4_InfraData._1_Repositories;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class Vp6DreStructureService(AccountPlanVp6IntegrationRepository repository, IVp6Client client)
{
    public async Task<Vp6DreStructureDto> GetAsync(int accountPlanId, int userId, int? integrationId = null,
        long versao = 1, string visao = "contabil", bool incluirContas = false, CancellationToken ct = default,
        DateOnly? dataInicio = null, DateOnly? dataFim = null)
    {
      
        if (accountPlanId <= 0 || integrationId <= 0 || versao <= 0 || string.IsNullOrWhiteSpace(visao) ||
            visao.Length > 100 || visao.Any(char.IsControl) ||
            dataInicio.HasValue != dataFim.HasValue || dataFim < dataInicio)
            throw new AccountPlanVp6Exception(AccountPlanVp6Error.InvalidRequest);
        if (await repository.GetAccessAsync(accountPlanId, userId, ct) == AccountPlanVp6Access.None)
            throw new AccountPlanVp6Exception(AccountPlanVp6Error.NotFound);
        // The existing persisted integration's PK is AccountPlanId, not an external company ID.
        // No ancestor/descendant fallback: that would silently select a different integration.
        if (integrationId.HasValue && integrationId != accountPlanId)
            throw new AccountPlanVp6Exception(AccountPlanVp6Error.IntegrationMismatch);
        var integration = await repository.GetAsync(accountPlanId, ct)
            ?? throw new AccountPlanVp6Exception(AccountPlanVp6Error.NotConfigured);
        if (!integration.Enabled) throw new AccountPlanVp6Exception(AccountPlanVp6Error.Disabled);
        if (string.IsNullOrWhiteSpace(integration.SchemaName) || integration.SchemaName.Any(char.IsControl))
            throw new AccountPlanVp6Exception(AccountPlanVp6Error.InvalidSchema);
        var branches = integration.BranchIds.Distinct().ToArray();
        if (branches.Any(id => id <= 0)) throw new AccountPlanVp6Exception(AccountPlanVp6Error.InvalidRequest);

        var response = await client.GetDreAsync(integration.SchemaName,
            new Vp6DreQuery(versao, dataInicio, dataFim, visao, incluirContas)
            {
                Filial = branches.Length == 1 ? branches[0] : null,
                Filiais = branches.Length > 1 ? branches : null
            }, ct);
        return Vp6DreStructureHelper.Extract(response, accountPlanId, integration.AccountPlanId, versao, visao, incluirContas);
    }
}
