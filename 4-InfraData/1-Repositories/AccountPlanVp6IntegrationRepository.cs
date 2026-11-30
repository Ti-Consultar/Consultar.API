using System.Data;
using _3_Domain._1_Entities;
using _4_InfraData._1_Context;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace _4_InfraData._1_Repositories;

public enum AccountPlanVp6Access { None, View, Edit }
public enum AccountPlanVp6PersistenceError { NotFound, Forbidden, Conflict }
public sealed class AccountPlanVp6PersistenceException(AccountPlanVp6PersistenceError error) : Exception
{
    public AccountPlanVp6PersistenceError Error { get; } = error;
}

public sealed class AccountPlanVp6IntegrationRepository(CoreServiceDbContext context)
{
    public async Task<AccountPlanVp6Access> GetAccessAsync(int accountPlanId, int userId, CancellationToken ct) =>
        (AccountPlanVp6Access)await new AccountPlanAccessRepository(context).GetAccessAsync(accountPlanId, userId, ct);

    public Task<AccountPlanVp6Integration?> GetAsync(int accountPlanId, CancellationToken ct) =>
        context.AccountPlanVp6Integrations.AsNoTracking().SingleOrDefaultAsync(x => x.AccountPlanId == accountPlanId, ct);

    public async Task<AccountPlanVp6Integration> SaveAsync(int accountPlanId, int userId, string schema, bool enabled,
        AccountPlanVp6Integration? expected, DateTimeOffset now, CancellationToken ct, long[] branchIds)
    {
        // No HTTP in this transaction. Serializable protects the missing-row range as well as updates
        // and permission reads. PK remains the final duplicate protection across processes.
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : await context.Database.BeginTransactionAsync(ct);
        AccountPlanVp6Integration? tracked = null;
        try
        {
            var access = await GetAccessAsync(accountPlanId, userId, ct);
            if (access == AccountPlanVp6Access.None) throw new AccountPlanVp6PersistenceException(AccountPlanVp6PersistenceError.NotFound);
            if (access != AccountPlanVp6Access.Edit) throw new AccountPlanVp6PersistenceException(AccountPlanVp6PersistenceError.Forbidden);

            var current = await GetAsync(accountPlanId, ct);
            // Identical concurrent requests are idempotent, including audit fields.
            if (current is not null && current.SchemaName == schema && current.Enabled == enabled && current.BranchIds.SequenceEqual(branchIds))
            {
                await transaction.CommitAsync(ct);
                return current;
            }
            if (!SameSnapshot(expected, current))
                throw new AccountPlanVp6PersistenceException(AccountPlanVp6PersistenceError.Conflict);

            tracked = current ?? new AccountPlanVp6Integration { AccountPlanId = accountPlanId, CreatedAt = now };
            if (current is null) context.AccountPlanVp6Integrations.Add(tracked);
            else context.AccountPlanVp6Integrations.Attach(tracked);
            tracked.SchemaName = schema;
            tracked.BranchIds = branchIds.ToArray();
            tracked.Enabled = enabled;
            tracked.UpdatedAt = now;
            tracked.UpdatedByUserId = userId;
            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return tracked;
        }
        catch (DbUpdateConcurrencyException)
        { throw new AccountPlanVp6PersistenceException(AccountPlanVp6PersistenceError.Conflict); }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException sql && IsConflict(sql))
        { throw new AccountPlanVp6PersistenceException(AccountPlanVp6PersistenceError.Conflict); }
        catch (SqlException ex) when (IsConflict(ex))
        { throw new AccountPlanVp6PersistenceException(AccountPlanVp6PersistenceError.Conflict); }
        finally
        {
            if (tracked is not null) context.Entry(tracked).State = EntityState.Detached;
            // Dispose rolls back uncommitted transactions, including cancellation and authorization failures.
        }
    }

    private static bool IsConflict(SqlException exception) => exception.Number is 2601 or 2627 or 1205;
    private static bool SameSnapshot(AccountPlanVp6Integration? a, AccountPlanVp6Integration? b) =>
        a is null ? b is null : b is not null && a.SchemaName == b.SchemaName && a.Enabled == b.Enabled && a.BranchIds.SequenceEqual(b.BranchIds) &&
            a.UpdatedAt == b.UpdatedAt && a.CreatedAt == b.CreatedAt && a.UpdatedByUserId == b.UpdatedByUserId;
}
