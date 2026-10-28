using _3_Domain._1_Entities;
using _4_InfraData._1_Context;
using Microsoft.EntityFrameworkCore;

namespace _4_InfraData._1_Repositories;

public sealed class CompanyConsultarIntegrationRepository
{
    private readonly CoreServiceDbContext _context;
    public CompanyConsultarIntegrationRepository(CoreServiceDbContext context) => _context = context;

    public Task<bool> CanAccessAsync(int companyId, int userId, CancellationToken cancellationToken) =>
        _context.CompanyUsers.AnyAsync(x =>
            x.UserId == userId && x.CompanyId == companyId && x.SubCompanyId == null &&
            x.Company != null && !x.Company.Deleted && x.GroupId == x.Company.GroupId,
            cancellationToken);

    public Task<CompanyConsultarIntegration?> GetAsync(int companyId, CancellationToken cancellationToken) =>
        _context.CompanyConsultarIntegration.SingleOrDefaultAsync(x => x.CompanyId == companyId, cancellationToken);

    public async Task SaveAsync(CompanyConsultarIntegration model, CancellationToken cancellationToken)
    {
        if (_context.Entry(model).State == EntityState.Detached)
            _context.CompanyConsultarIntegration.Add(model);
        await _context.SaveChangesAsync(cancellationToken);
    }
}
