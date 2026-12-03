using System.Text.Json;
using _2___Application._1_Services.DRE.V2;
using _3_Domain._1_Entities;
using _3_Domain._2_Enum_s;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ConsultarMRP.Tests.DRE.V2;

public sealed class DreStructureTests
{
    [Fact]
    public async Task Structure_matches_report_catalog_without_balances_or_vp6_configuration()
    {
        using var db = CreateDb();
        SeedScope(db);
        SeedStructure(db);
        await db.SaveChangesAsync();
        var result = await Service(db).GetAsync(20, 7);
        Assert.Equal(20, result.AccountPlanId);
        Assert.Equal(DreRowCatalog.All.Select(d => d.Code), result.Rows.Select(r => r.Code));
        var boundReport = DreV2Mapper.BindCatalog(new DreV2Fixture().Legacy);
        Assert.Equal(boundReport.Select(b => b.TotalizerId), result.Rows.Select(r => r.Source.TotalizerId));
        Assert.Equal(boundReport.Select(b => b.ClassificationId), result.Rows.Select(r => r.Source.ClassificationId));
        Assert.All(result.Rows.Where(r => r.CanMap), r => Assert.Equal("classification", r.RowType));
        var dep = result.Rows.Single(r => r.Code == "DEPRECIATION_EXPENSE");
        var addback = result.Rows.Single(r => r.Code == "EBITDA_DEPRECIATION_ADDBACK");
        Assert.Equal(dep.Source.ClassificationId, addback.Source.ClassificationId);
        Assert.True(dep.CanMap);
        Assert.False(addback.CanMap);
        Assert.Null(result.Rows.Single(r => r.Code == "FINANCIAL_RESULT").Source.TotalizerId);
        var json = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("\"Values\"", json);
        Assert.DoesNotContain("\"Datas\"", json);
        Assert.Empty(db.ChangeTracker.Entries().Where(e => e.State == EntityState.Modified));
    }

    [Theory]
    [InlineData(20, null, null, true)]
    [InlineData(41, null, null, true)]
    [InlineData(41, 20, null, true)]
    [InlineData(41, 20, 30, true)]
    [InlineData(20, 20, 30, false)]
    [InlineData(41, 20, 31, false)]
    [InlineData(40, 20, null, false)]
    public async Task Scope_permissions_follow_group_company_and_branch(int plan, int? company, int? branch, bool allowed)
    {
        using var db = CreateDb();
        SeedScope(db, false);
        db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, CompanyId = company, SubCompanyId = branch, PermissionId = 2 });
        await db.SaveChangesAsync();
        if (allowed) Assert.Empty((await Service(db).GetAsync(plan, 7)).Rows);
        else await Assert.ThrowsAsync<KeyNotFoundException>(() => Service(db).GetAsync(plan, 7));
    }

    [Fact]
    public async Task Optional_rows_are_omitted_when_not_configured()
    {
        using var db = CreateDb();
        SeedScope(db);
        SeedStructure(db);
        var optionalNames = DreRowCatalog.All.Where(d => !d.Required).Select(d => d.LegacySourceName).ToArray();
        db.AccountPlanClassification.RemoveRange(db.AccountPlanClassification.Local.Where(c => optionalNames.Contains(c.Name)).ToArray());
        db.TotalizerClassification.RemoveRange(db.TotalizerClassification.Local.Where(t => optionalNames.Contains(t.Name)).ToArray());
        await db.SaveChangesAsync();
        var result = await Service(db).GetAsync(20, 7);
        Assert.Equal(DreRowCatalog.All.Where(d => d.Required).Select(d => d.Code), result.Rows.Select(r => r.Code));
    }

    [Fact]
    public async Task Rejects_invalid_missing_and_incomplete_plans()
    {
        using var db = CreateDb();
        SeedScope(db);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => Service(db).GetAsync(0, 7));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service(db).GetAsync(999, 7));
        Assert.Empty((await Service(db).GetAsync(20, 7)).Rows);
        db.TotalizerClassification.Add(new TotalizerClassificationModel { Id = 1, AccountPlanId = 20, Name = "Incomplete", TypeOrder = 11 });
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DreV2MappingException>(() => Service(db).GetAsync(20, 7));
    }

    [Fact]
    public async Task Duplicate_source_names_are_rejected_instead_of_picking_first()
    {
        using var db = CreateDb();
        SeedScope(db);
        SeedStructure(db);
        var source = db.TotalizerClassification.Local.First();
        db.TotalizerClassification.Add(new TotalizerClassificationModel { Id = 999, AccountPlanId = 20, Name = source.Name, TypeOrder = 11 });
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DreV2MappingException>(() => Service(db).GetAsync(20, 7));
    }

    [Fact]
    public async Task Configured_structure_changes_only_presentation_and_keeps_permissions()
    {
        using var db = CreateDb();
        SeedScope(db);
        SeedStructure(db);
        await db.SaveChangesAsync();
        var original = await Service(db).GetAsync(20, 7);
        var layouts = new DreLayoutProfileService(db, Microsoft.Extensions.Options.Options.Create(new DreLayoutOptions {
            OtherOperatingResultsV2 = [new() { GroupId = 10, AccountPlanId = 20 }] }));
        var service = new DreStructureService(db, new AccountPlanAccessRepository(db), layouts);
        var result = await service.GetAsync(20, 7);
        var expected = DreOperatingResultsLayout.Apply(original);
        Assert.Equal("(-) Custos Operacionais", result.Rows.Single(r => r.Code == "COST_OF_SERVICES").Name);
        Assert.Equal("(-) Despesas Variáveis", result.Rows.Single(r => r.Code == "VARIABLE_EXPENSES").Name);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(result));
        Assert.False(result.Rows.Single(r => r.Code == DreOperatingResultsLayout.GroupCode).CanMap);
        foreach (var old in original.Rows)
            Assert.Equal(JsonSerializer.Serialize(old.Source), JsonSerializer.Serialize(result.Rows.Single(r => r.Code == old.Code).Source));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetAsync(20, 999));
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(await Service(db).GetAsync(20, 7)));
        Assert.False(db.ChangeTracker.HasChanges());
    }

    private static DreStructureService Service(CoreServiceDbContext db) => new(db, new AccountPlanAccessRepository(db),
        new DreLayoutProfileService(db, Microsoft.Extensions.Options.Options.Create(new DreLayoutOptions())));
    private static CoreServiceDbContext CreateDb() => new(new DbContextOptionsBuilder<CoreServiceDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static void SeedScope(CoreServiceDbContext db, bool grant = true)
    {
        db.Groups.Add(new GroupModel { Id = 10, Name = "Group", BusinessEntityId = 1 });
        db.Companies.Add(new CompanyModel { Id = 20, Name = "Company", GroupId = 10, BusinessEntityId = 1 });
        db.SubCompanies.Add(new SubCompanyModel { Id = 30, Name = "Branch", CompanyId = 20, BusinessEntityId = 1 });
        db.AccountPlans.AddRange(new AccountPlansModel { Id = 20, GroupId = 10, CompanyId = 20 },
            new AccountPlansModel { Id = 40, GroupId = 10 },
            new AccountPlansModel { Id = 41, GroupId = 10, CompanyId = 20, SubCompanyId = 30 });
        if (grant) db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, PermissionId = 2 });
    }

    private static void SeedStructure(CoreServiceDbContext db)
    {
        // The fixture models report output. Depreciation is persisted only once;
        // the operating-expense occurrence is created by the report at runtime.
        var sources = new DreV2Fixture().Legacy.Realizado.Months[0].Totalizer;
        foreach (var totalizer in sources)
        {
            db.TotalizerClassification.Add(new TotalizerClassificationModel
                { Id = totalizer.Id, AccountPlanId = 20, Name = totalizer.Name, TypeOrder = 11 });
            foreach (var classification in totalizer.Classifications)
            {
                if (totalizer.Name == "(-) Despesas Operacionais" && classification.Name == "Despesas com Depreciação") continue;
                db.AccountPlanClassification.Add(new AccountPlanClassification
                {
                    Id = classification.Id, AccountPlanId = 20, Name = classification.Name,
                    TypeOrder = classification.TypeOrder, TypeClassification = ETypeClassification.DRE,
                    TotalizerClassificationId = totalizer.Id
                });
            }
        }
    }
}
