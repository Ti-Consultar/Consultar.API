using _3_Domain._1_Entities;
using _4_InfraData._1_Repositories;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class AccountPlanVp6IntegrationService(AccountPlanVp6IntegrationRepository repository, IVp6Client vp6, TimeProvider clock)
{
    public async Task<Vp6BranchPage> GetBranchesAsync(int accountPlanId, int userId, int page, int pageSize, CancellationToken ct, string? schemaName = null)
    {
        await AuthorizeAsync(accountPlanId, userId, true, ct);
        if (page < 1 || pageSize < 1) throw new AccountPlanVp6Exception(AccountPlanVp6Error.InvalidPagination);
        if (schemaName is not null)
        {
            var organization = await GetOrganizationAsync(RequireSchema(schemaName), ct);
            return await vp6.GetBranchesPageAsync(organization.SchemaName!, page, pageSize, ct);
        }
        var configuration = await repository.GetAsync(accountPlanId, ct)
            ?? throw new AccountPlanVp6Exception(AccountPlanVp6Error.NotConfigured);
        return await vp6.GetBranchesPageAsync(configuration.SchemaName, page, pageSize, ct);
    }

    public async Task<AccountPlanVp6Configuration> GetAsync(int accountPlanId, int userId, CancellationToken ct)
    {
        await AuthorizeAsync(accountPlanId, userId, false, ct);
        return Map(accountPlanId, await repository.GetAsync(accountPlanId, ct));
    }

    public async Task<IReadOnlyList<Vp6Organization>> GetOrganizationsAsync(int accountPlanId, int userId, CancellationToken ct)
    {
        await AuthorizeAsync(accountPlanId, userId, true, ct);
        return await vp6.GetOrganizationsAsync(ct);
    }

    public async Task<AccountPlanVp6ConnectionResult> TestAsync(int accountPlanId, int userId, string schema, CancellationToken ct)
    {
        await AuthorizeAsync(accountPlanId, userId, true, ct);
        return await ValidateConnectionAsync(RequireSchema(schema), ct);
    }

    public async Task<AccountPlanVp6Configuration> SaveAsync(int accountPlanId, int userId, AccountPlanVp6SaveRequest request, CancellationToken ct)
    {
        await AuthorizeAsync(accountPlanId, userId, true, ct);
        var schema = RequireSchema(request.SchemaName);
        if (!request.Enabled.HasValue) throw new AccountPlanVp6Exception(AccountPlanVp6Error.InvalidRequest);
        var enabled = request.Enabled.Value;
        var expected = await repository.GetAsync(accountPlanId, ct);
        var branchId = request.BranchId;
        // Legacy null links can only be preserved unchanged or disabled; never created or reactivated.
        if (branchId is null && (expected is null || expected.BranchId is not null ||
            expected.SchemaName != schema || (!expected.Enabled && enabled)))
            throw new AccountPlanVp6Exception(AccountPlanVp6Error.BranchRequired);
        if (expected is null || expected.SchemaName != schema || expected.BranchId != branchId || (!expected.Enabled && enabled))
        {
            schema = (await ValidateConnectionAsync(schema, ct)).SchemaName;
            var branches = await vp6.GetBranchesAsync(schema, ct);
            var matches = branches.Count(x => x.Id == branchId);
            if (matches == 0) throw new AccountPlanVp6Exception(AccountPlanVp6Error.BranchNotListed);
            if (matches != 1) throw new Vp6Exception(Vp6Error.InvalidResponse);
        }

        try
        {
            var saved = await repository.SaveAsync(accountPlanId, userId, schema, enabled, expected, clock.GetUtcNow(), ct, branchId);
            return Map(accountPlanId, saved);
        }
        catch (AccountPlanVp6PersistenceException ex)
        {
            throw new AccountPlanVp6Exception(ex.Error switch
            {
                AccountPlanVp6PersistenceError.NotFound => AccountPlanVp6Error.NotFound,
                AccountPlanVp6PersistenceError.Forbidden => AccountPlanVp6Error.Forbidden,
                _ => AccountPlanVp6Error.Conflict
            });
        }
    }

    private async Task AuthorizeAsync(int accountPlanId, int userId, bool edit, CancellationToken ct)
    {
        var access = await repository.GetAccessAsync(accountPlanId, userId, ct);
        if (access == AccountPlanVp6Access.None) throw new AccountPlanVp6Exception(AccountPlanVp6Error.NotFound);
        if (edit && access != AccountPlanVp6Access.Edit) throw new AccountPlanVp6Exception(AccountPlanVp6Error.Forbidden);
    }

    private async Task<AccountPlanVp6ConnectionResult> ValidateConnectionAsync(string schema, CancellationToken ct)
    {
        var organization = await GetOrganizationAsync(schema, ct);
        var versions = await vp6.GetVersionsAsync(organization.SchemaName!, ct);
        return new AccountPlanVp6ConnectionResult(true, organization.SchemaName!, organization.Name, versions.Count,
            versions.Count == 0 ? "Conexão realizada, mas nenhuma versão disponível." : "Conexão realizada.", clock.GetUtcNow());
    }

    private async Task<Vp6Organization> GetOrganizationAsync(string schema, CancellationToken ct)
    {
        var organizations = await vp6.GetOrganizationsAsync(ct);
        // Exact identity; no case folding or guessed mapping by display name.
        var matches = organizations.Where(x => string.Equals(x.SchemaName, schema, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) throw new AccountPlanVp6Exception(AccountPlanVp6Error.SchemaNotListed);
        if (matches.Count != 1) throw new Vp6Exception(Vp6Error.InvalidResponse);
        return matches[0];
    }

    private static string RequireSchema(string? schema)
    {
        schema = schema?.Trim();
        if (string.IsNullOrWhiteSpace(schema) || schema.Any(char.IsControl))
            throw new AccountPlanVp6Exception(AccountPlanVp6Error.InvalidSchema);
        return schema;
    }

    private static AccountPlanVp6Configuration Map(int accountPlanId, AccountPlanVp6Integration? entity) => entity is null
        ? new(accountPlanId, false, null, false, null, null, null)
        : new(accountPlanId, true, entity.SchemaName, entity.Enabled, entity.CreatedAt, entity.UpdatedAt, entity.UpdatedByUserId, entity.BranchId);
}
