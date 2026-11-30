using _4_InfraData._1_Context;
using Microsoft.EntityFrameworkCore;

namespace _4_InfraData._1_Repositories;

public enum AccountPlanAccess { None, View, Edit }

public sealed class AccountPlanAccessRepository(CoreServiceDbContext context)
{
    public async Task<AccountPlanAccess> GetAccessAsync(int accountPlanId, int userId, CancellationToken ct)
    {
        // Resolve the exact scope represented by the plan, never infer a company from its ID.
        var plan = await context.AccountPlans.AsNoTracking()
            .Where(p => p.Id == accountPlanId && !p.Group.Deleted &&
                (p.CompanyId == null || (!p.Company!.Deleted && p.Company.GroupId == p.GroupId)) &&
                (p.SubCompanyId == null || (p.CompanyId != null && !p.SubCompany!.Deleted && p.SubCompany.CompanyId == p.CompanyId)))
            .Select(p => new { p.GroupId, p.CompanyId, p.SubCompanyId })
            .SingleOrDefaultAsync(ct);
        if (plan is null) return AccountPlanAccess.None;

        // Same downward scope inheritance used by financial reports: group -> company -> subcompany.
        // Child/sibling permissions never authorize a parent or another branch.
        var permissions = await context.CompanyUsers.AsNoTracking()
            .Where(access => access.UserId == userId && access.GroupId == plan.GroupId &&
                ((access.CompanyId == null && access.SubCompanyId == null) ||
                 (plan.CompanyId != null && access.CompanyId == plan.CompanyId &&
                    (access.SubCompanyId == null ||
                     (plan.SubCompanyId != null && access.SubCompanyId == plan.SubCompanyId)))))
            .Select(access => access.PermissionId).ToListAsync(ct);
        if (permissions.Count == 0) return AccountPlanAccess.None;
        return permissions.Contains(1) ? AccountPlanAccess.Edit : AccountPlanAccess.View;
    }

}
