using System.Net;
using System.Security.Claims;
using _2___Application._1_Services.Integrations.Vp6;
using _3_Domain._1_Entities;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using ConsultarMRP.API.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ConsultarMRP.Tests.Integrations;

public sealed class AccountPlanVp6IntegrationTests
{
    [Fact]
    public async Task Dre_forwards_explicit_period_and_version_without_inventing_a_year()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        await new Vp6DreStructureService(f.Repository, f.Client).GetAsync(20, 7, versao: 2, incluirContas: true,
            dataInicio: new DateOnly(2026, 1, 1), dataFim: new DateOnly(2026, 12, 1));
        Assert.Equal(new Vp6DreQuery(2, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 1), "contabil", true)
            { Filial = 4 }, f.Client.LastDreQuery);
    }

    [Theory]
    [InlineData("2026-01-01", null)]
    [InlineData(null, "2026-12-01")]
    [InlineData("2026-12-01", "2026-01-01")]
    public async Task Dre_rejects_incomplete_or_reversed_period(string? start, string? end)
    {
        using var f = new Fixture();
        Assert.Equal(AccountPlanVp6Error.InvalidRequest, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            new Vp6DreStructureService(f.Repository, f.Client).GetAsync(20, 7,
                dataInicio: start is null ? null : DateOnly.Parse(start),
                dataFim: end is null ? null : DateOnly.Parse(end)))).Error);
        Assert.Null(f.Client.LastDreQuery);
    }

    [Fact]
    public async Task Dre_uses_canonical_link_defaults_and_explicit_selection()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var service = new Vp6DreStructureService(f.Repository, f.Client);
        var result = await service.GetAsync(20, 7);
        Assert.Equal(20, result.IntegrationId);
        Assert.Empty(result.Groups);
        Assert.Equal(new Vp6DreQuery(1, null, null, "contabil", false) { Filial = 4 }, f.Client.LastDreQuery);
        await service.GetAsync(20, 7, 20, 3, "gerencial", true);
        Assert.Equal(new Vp6DreQuery(3, null, null, "gerencial", true) { Filial = 4 }, f.Client.LastDreQuery);
        Assert.Equal("alpha", f.Client.LastDreSchema);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(20)]
    [InlineData(41)]
    public async Task Dre_group_permission_authorizes_each_canonical_scope(int planId)
    {
        using var f = new Fixture(0);
        f.Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, PermissionId = 2 });
        f.Db.AccountPlanVp6Integrations.Add(new AccountPlanVp6Integration
            { AccountPlanId = planId, Enabled = true, SchemaName = "tenant-" + planId });
        await f.Db.SaveChangesAsync();
        var result = await new Vp6DreStructureService(f.Repository, f.Client).GetAsync(planId, 7);
        Assert.Equal(planId, result.IntegrationId);
        Assert.Equal("tenant-" + planId, f.Client.LastDreSchema);
        Assert.Null(f.Client.LastDreQuery!.Filial);
    }

    [Fact]
    public async Task Dre_does_not_reuse_another_plans_or_an_old_configurations_context()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        f.Db.AccountPlanVp6Integrations.Add(new AccountPlanVp6Integration
            { AccountPlanId = 21, Enabled = true, SchemaName = "beta", BranchIds = [5] });
        await f.Db.SaveChangesAsync();
        var service = new Vp6DreStructureService(f.Repository, f.Client);
        await service.GetAsync(20, 7);
        Assert.Equal("alpha", f.Client.LastDreSchema);
        await service.GetAsync(21, 7);
        Assert.Equal("beta", f.Client.LastDreSchema);
        Assert.Equal(5L, f.Client.LastDreQuery!.Filial);
        var link = (await f.Repository.GetAsync(20, default))!;
        f.Db.Attach(link);
        link.SchemaName = "changed";
        link.BranchIds = [];
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        await service.GetAsync(20, 7);
        Assert.Equal("changed", f.Client.LastDreSchema);
        Assert.Null(f.Client.LastDreQuery!.Filial);
    }

    [Theory]
    [InlineData(0, 1, "contabil")]
    [InlineData(20, 0, "contabil")]
    [InlineData(20, 1, " ")]
    public async Task Dre_rejects_invalid_parameters(int plan, long version, string view)
    {
        using var f = new Fixture();
        Assert.Equal(AccountPlanVp6Error.InvalidRequest, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            new Vp6DreStructureService(f.Repository, f.Client).GetAsync(plan, 7, versao: version, visao: view))).Error);
        Assert.Null(f.Client.LastDreQuery);
    }

    [Theory]
    [InlineData(false, true, 20, AccountPlanVp6Error.NotConfigured)]
    [InlineData(true, false, 20, AccountPlanVp6Error.Disabled)]
    [InlineData(true, true, 21, AccountPlanVp6Error.IntegrationMismatch)]
    public async Task Dre_rejects_unavailable_or_unrelated_links(bool seed, bool enabled, int integrationId, AccountPlanVp6Error error)
    {
        using var f = new Fixture();
        if (seed) await f.SeedConfiguration(enabled);
        var service = new Vp6DreStructureService(f.Repository, f.Client);
        Assert.Equal(error, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => service.GetAsync(20, 7, integrationId))).Error);
        Assert.Null(f.Client.LastDreQuery);
    }

    [Fact]
    public async Task Dre_sends_all_linked_branches_in_one_query()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var link = (await f.Repository.GetAsync(20, default))!;
        f.Db.Attach(link);
        link.BranchIds = [4, 5];
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        var result = await new Vp6DreStructureService(f.Repository, f.Client).GetAsync(20, 7);
        Assert.Empty(result.Groups);
        Assert.Equal(new long[] { 4, 5 }, f.Client.LastDreQuery!.Filiais);
        Assert.Null(f.Client.LastDreQuery.Filial);
        Assert.Equal("alpha", f.Client.LastDreSchema);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(41)]
    [InlineData(20)]
    public async Task Dre_uses_existing_scope_authorization(int planId)
    {
        using var f = new Fixture(0);
        Assert.Equal(AccountPlanVp6Error.NotFound, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            new Vp6DreStructureService(f.Repository, f.Client).GetAsync(planId, 7))).Error);
        Assert.Null(f.Client.LastDreQuery);
    }

    [Fact]
    public async Task Selected_schema_branches_can_be_loaded_before_save()
    {
        using var f = new Fixture();
        await f.Service.GetBranchesAsync(20, 7, 2, 100, default, " beta ");
        Assert.Equal(new[] { "organizations", "branches:beta:2:100" }, f.Client.Trace);
        Assert.Null(await f.Repository.GetAsync(20, default));
    }

    [Theory]
    [InlineData(0, AccountPlanVp6Error.NotFound)]
    [InlineData(2, AccountPlanVp6Error.Forbidden)]
    public async Task Selected_schema_is_authorized_before_any_external_call(int permission, AccountPlanVp6Error error)
    {
        using var f = new Fixture(permission);
        Assert.Equal(error, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            f.Service.GetBranchesAsync(20, 7, 1, 100, default, "beta"))).Error);
        Assert.Empty(f.Client.Trace);
    }

    [Fact]
    public async Task Unlisted_schema_cannot_load_branches()
    {
        using var f = new Fixture();
        Assert.Equal(AccountPlanVp6Error.SchemaNotListed, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            f.Service.GetBranchesAsync(20, 7, 1, 100, default, "unknown"))).Error);
        Assert.Equal(new[] { "organizations" }, f.Client.Trace);
    }

    [Fact]
    public async Task Branch_id_is_persisted_and_returned_and_change_is_validated()
    {
        using var f = new Fixture();
        var created = await f.Service.SaveAsync(20, 7, Request("alpha", true), default);
        Assert.Equal(new long[] { 4 }, created.BranchIds);
        Assert.True(created.Complete);
        Assert.Equivalent(created, await f.Service.GetAsync(20, 7, default));
        f.Client.Trace.Clear();
        var changed = await f.Service.SaveAsync(20, 7, Request("alpha", false, 5), default);
        Assert.Equal(new long[] { 5 }, (await f.Repository.GetAsync(20, default))!.BranchIds);
        Assert.Equal(new long[] { 5 }, changed.BranchIds);
        Assert.Equal(new[] { "organizations", "versions:alpha", "all-branches:alpha" }, f.Client.Trace);
    }

    [Fact]
    public async Task Branch_from_another_schema_is_rejected_without_mutation()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var before = await f.Service.GetAsync(20, 7, default);
        var result = Assert.IsType<ObjectResult>(await f.Controller().Save(20, Request("beta", true, 5), default));
        Assert.Equal(422, result.StatusCode);
        Assert.Equal("AccountPlanVp6BranchNotListed", Assert.IsType<ProblemDetails>(result.Value).Extensions["code"]);
        Assert.Equivalent(before, await f.Service.GetAsync(20, 7, default));
    }

    [Fact]
    public async Task Branch_lookup_failure_preserves_existing_link()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var before = await f.Service.GetAsync(20, 7, default);
        f.Client.BranchFailure = new Vp6Exception(Vp6Error.Timeout);
        await Assert.ThrowsAsync<Vp6Exception>(() => f.Service.SaveAsync(20, 7, Request("alpha", true, 5), default));
        Assert.Equivalent(before, await f.Service.GetAsync(20, 7, default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task New_links_accept_no_branches(bool enabled)
    {
        using var f = new Fixture();
        var saved = await f.Service.SaveAsync(20, 7, Request("alpha", enabled, null), default);
        Assert.Empty(saved.BranchIds!);
        Assert.True(saved.Complete);
        Assert.Equal(new[] { "organizations", "versions:alpha" }, f.Client.Trace);
    }

    [Theory]
    [InlineData("{\"schemaName\":\"alpha\",\"enabled\":true}")]
    [InlineData("{\"schemaName\":\"alpha\",\"enabled\":true,\"branchIds\":null}")]
    [InlineData("{\"schemaName\":\"alpha\",\"enabled\":true,\"branchIds\":[]}")]
    public async Task Optional_branch_list_can_create_and_reactivate(string json)
    {
        using var f = new Fixture();
        var request = System.Text.Json.JsonSerializer.Deserialize<AccountPlanVp6SaveRequest>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Empty((await f.Service.SaveAsync(20, 7, request, default)).BranchIds!);
        await f.Service.SaveAsync(20, 7, new() { SchemaName = "alpha", Enabled = false }, default);
        Assert.True((await f.Service.SaveAsync(20, 7, request, default)).Enabled);
        Assert.Empty((await f.Service.GetAsync(20, 7, default)).BranchIds!);
    }

    [Fact]
    public async Task Multiple_branches_are_normalized_persisted_and_can_be_removed()
    {
        using var f = new Fixture();
        var saved = await f.Service.SaveAsync(20, 7, new() { SchemaName = "alpha", Enabled = true, BranchIds = [5, 4, 5] }, default);
        Assert.Equal(new long[] { 4, 5 }, saved.BranchIds);
        Assert.Equal(new long[] { 4, 5 }, (await f.Repository.GetAsync(20, default))!.BranchIds);
        f.Client.Trace.Clear();
        var repeated = await f.Service.SaveAsync(20, 7, new() { SchemaName = "alpha", Enabled = true, BranchIds = [5, 4] }, default);
        Assert.Equal(saved.UpdatedAt, repeated.UpdatedAt);
        Assert.Empty(f.Client.Trace);
        var cleared = await f.Service.SaveAsync(20, 7, Request("alpha", true, null), default);
        Assert.Empty(cleared.BranchIds!);
        Assert.True(cleared.Complete);
    }

    [Fact]
    public async Task Any_unlisted_branch_rejects_entire_selection()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        Assert.Equal(AccountPlanVp6Error.BranchNotListed, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            f.Service.SaveAsync(20, 7, new() { SchemaName = "alpha", Enabled = true, BranchIds = [4, 99] }, default))).Error);
        Assert.Equal(new long[] { 4 }, (await f.Repository.GetAsync(20, default))!.BranchIds);
    }

    [Fact]
    public async Task Concurrent_branch_only_change_is_detected_even_without_audit_change()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        f.Client.OnVersions = async () =>
        {
            using var other = f.NewContext();
            var row = await other.AccountPlanVp6Integrations.SingleAsync();
            row.BranchIds = [99];
            await other.SaveChangesAsync();
        };
        Assert.Equal(AccountPlanVp6Error.Conflict, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            f.Service.SaveAsync(20, 7, Request("alpha", true, 5), default))).Error);
        Assert.Equal(new long[] { 99 }, (await f.Repository.GetAsync(20, default))!.BranchIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Branch_page_uses_saved_schema_without_changing_configuration(bool enabled)
    {
        using var f = new Fixture();
        await f.SeedConfiguration(enabled);
        var before = await f.Service.GetAsync(20, 7, default);
        using var cancellation = new CancellationTokenSource();
        var result = Assert.IsType<OkObjectResult>(await f.Controller().Branches(20, cancellation.Token, 2, 10));
        Assert.IsType<Vp6BranchPage>(result.Value);
        Assert.Equal(new[] { "branches:alpha:2:10" }, f.Client.Trace);
        Assert.Equal(cancellation.Token, f.Client.LastToken);
        Assert.Equivalent(before, await f.Service.GetAsync(20, 7, default));
    }

    [Theory]
    [InlineData(0, AccountPlanVp6Error.NotFound)]
    [InlineData(2, AccountPlanVp6Error.Forbidden)]
    public async Task Branch_page_authorizes_before_external_calls(int permission, AccountPlanVp6Error error)
    {
        using var f = new Fixture(permission);
        await f.SeedConfiguration();
        Assert.Equal(error, (await Assert.ThrowsAsync<AccountPlanVp6Exception>(() =>
            f.Service.GetBranchesAsync(20, 7, 1, 1000, default))).Error);
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task Branch_page_requires_configuration()
    {
        using var f = new Fixture();
        var result = Assert.IsType<ObjectResult>(await f.Controller().Branches(20, default));
        Assert.Equal(409, result.StatusCode);
        Assert.Equal("AccountPlanVp6NotConfigured", Assert.IsType<ProblemDetails>(result.Value).Extensions["code"]);
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task Branch_failure_preserves_configuration_and_uses_existing_error_mapping()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var before = await f.Service.GetAsync(20, 7, default);
        f.Client.Failure = new Vp6Exception(Vp6Error.Unavailable);
        var result = Assert.IsType<ObjectResult>(await f.Controller().Branches(20, default));
        Assert.Equal(503, result.StatusCode);
        Assert.Equivalent(before, await f.Service.GetAsync(20, 7, default));
        Assert.Single(f.Client.Trace);
    }

    [Fact]
    public async Task Branch_page_propagates_cancellation()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Controller().Branches(20, cancellation.Token));
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData(0, 1000)]
    [InlineData(1, 0)]
    [InlineData(-1, 10)]
    public async Task Branch_page_rejects_invalid_pagination(int page, int size)
    {
        using var f = new Fixture();
        var result = Assert.IsType<ObjectResult>(await f.Controller().Branches(20, default, page, size));
        Assert.Equal(400, result.StatusCode);
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(20)]
    [InlineData(41)]
    public async Task Group_company_and_subcompany_are_configurable_by_account_plan_id(int accountPlanId)
    {
        using var f = new Fixture(permission: 0);
        f.Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, PermissionId = 1 });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        var saved = await f.Service.SaveAsync(accountPlanId, 7, Request("alpha", true), default);
        Assert.Equal(accountPlanId, saved.AccountPlanId);
        Assert.Equivalent(saved, await f.Service.GetAsync(accountPlanId, 7, default));
        Assert.Equal("alpha", (await f.Repository.GetAsync(accountPlanId, default))!.SchemaName);
    }

    [Fact]
    public async Task Three_levels_keep_independent_configuration_and_audit()
    {
        using var f = new Fixture(permission: 0);
        f.Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, PermissionId = 1 });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        await f.Service.SaveAsync(40, 7, Request("alpha", true), default);
        await f.Service.SaveAsync(20, 7, Request("beta", false), default);
        await f.Service.SaveAsync(41, 7, Request("alpha", false), default);
        Assert.True((await f.Service.GetAsync(40, 7, default)).Enabled);
        Assert.Equal("beta", (await f.Service.GetAsync(20, 7, default)).SchemaName);
        Assert.False((await f.Service.GetAsync(41, 7, default)).Enabled);
        Assert.False((await f.Service.GetAsync(42, 7, default)).Configured);
        Assert.Equal(3, await f.Db.AccountPlanVp6Integrations.CountAsync());
    }

    [Theory]
    [InlineData(null, null, 40, true)]
    [InlineData(null, null, 41, true)]
    [InlineData(20, null, 20, true)]
    [InlineData(20, null, 41, true)]
    [InlineData(20, null, 40, false)]
    [InlineData(20, null, 43, false)]
    [InlineData(20, 30, 41, true)]
    [InlineData(20, 30, 42, false)]
    [InlineData(20, 30, 20, false)]
    [InlineData(20, 30, 40, false)]
    public async Task Permission_inheritance_never_grants_parent_or_sibling_access(int? companyId, int? subCompanyId, int planId, bool allowed)
    {
        using var f = new Fixture(permission: 0);
        f.Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, CompanyId = companyId, SubCompanyId = subCompanyId, PermissionId = 1 });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        if (allowed) Assert.True((await f.Service.TestAsync(planId, 7, "alpha", default)).Success);
        else
        {
            var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.TestAsync(planId, 7, "alpha", default));
            Assert.Equal(AccountPlanVp6Error.NotFound, ex.Error);
            Assert.Equal(0, f.Client.Calls);
        }
    }

    [Fact]
    public async Task Inherited_view_does_not_grant_edit()
    {
        using var f = new Fixture(permission: 0);
        f.Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, PermissionId = 2 });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        Assert.False((await f.Service.GetAsync(41, 7, default)).Configured);
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.SaveAsync(41, 7, Request("alpha", true), default));
        Assert.Equal(AccountPlanVp6Error.Forbidden, ex.Error);
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData("group")]
    [InlineData("company")]
    [InlineData("subcompany")]
    [InlineData("inconsistent")]
    public async Task Deleted_or_inconsistent_scope_blocks_subcompany_plan(string scope)
    {
        using var f = new Fixture();
        using (var db = f.NewContext())
        {
            if (scope == "group") (await db.Groups.FindAsync(10))!.Deleted = true;
            if (scope == "company") (await db.Companies.FindAsync(20))!.Deleted = true;
            if (scope == "subcompany") (await db.SubCompanies.FindAsync(30))!.Deleted = true;
            if (scope == "inconsistent") (await db.AccountPlans.FindAsync(41))!.CompanyId = 21;
            await db.SaveChangesAsync();
        }
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.TestAsync(41, 7, "alpha", default));
        Assert.Equal(AccountPlanVp6Error.NotFound, ex.Error);
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task Read_without_configuration_is_explicit_and_does_not_create_or_call_vp6()
    {
        using var f = new Fixture();
        var result = await f.Service.GetAsync(20, 7, default);
        Assert.False(result.Configured);
        Assert.False(result.Enabled);
        Assert.Null(result.SchemaName);
        Assert.Null(result.UpdatedAt);
        Assert.Empty(await f.Db.AccountPlanVp6Integrations.ToListAsync());
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task View_permission_reads_existing_configuration()
    {
        using var f = new Fixture(permission: 2);
        await f.SeedConfiguration();
        var result = await f.Service.GetAsync(20, 7, default);
        Assert.True(result.Configured);
        Assert.Equal("alpha", result.SchemaName);
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData(0, "get")]
    [InlineData(0, "organizations")]
    [InlineData(0, "test")]
    [InlineData(0, "save")]
    [InlineData(2, "organizations")]
    [InlineData(2, "test")]
    [InlineData(2, "save")]
    public async Task Authorization_precedes_data_and_external_access(int permission, string operation)
    {
        using var f = new Fixture(permission);
        await f.SeedConfiguration();
        var before = await f.Repository.GetAsync(20, default);
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => Invoke(f, operation));
        Assert.Equal(permission == 0 ? AccountPlanVp6Error.NotFound : AccountPlanVp6Error.Forbidden, ex.Error);
        Assert.Equal(0, f.Client.Calls);
        AssertSnapshot(before!, (await f.Repository.GetAsync(20, default))!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deleted_or_missing_companies_are_hidden(bool deleted)
    {
        using var f = new Fixture();
        using (var db = f.NewContext())
        {
            if (deleted) { var company = await db.Companies.FindAsync(20); company!.Deleted = true; await db.SaveChangesAsync(); }
        }
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.TestAsync(deleted ? 20 : 999, 7, "alpha", default));
        Assert.Equal(AccountPlanVp6Error.NotFound, ex.Error);
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task Subcompany_edit_cannot_escalate_company_view_permission()
    {
        using var f = new Fixture(2);
        f.Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, CompanyId = 20, SubCompanyId = 30, PermissionId = 1 });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.TestAsync(20, 7, "alpha", default));
        Assert.Equal(AccountPlanVp6Error.Forbidden, ex.Error);
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Testing_unsaved_selection_returns_versions_and_does_not_mutate(int count)
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var before = await f.Repository.GetAsync(20, default);
        f.Client.VersionCount = count;
        var result = await f.Service.TestAsync(20, 7, " beta ", default);
        Assert.True(result.Success);
        Assert.Equal("beta", result.SchemaName);
        Assert.Equal("Empresa beta", result.OrganizationName);
        Assert.Equal(count, result.VersionsCount);
        Assert.Equal(count == 0 ? "Conexão realizada, mas nenhuma versão disponível." : "Conexão realizada.", result.Message);
        Assert.Equal(f.Clock.Now, result.CheckedAt);
        Assert.Equal(new[] { "organizations", "versions:beta" }, f.Client.Trace);
        AssertSnapshot(before!, (await f.Repository.GetAsync(20, default))!);
    }

    [Fact]
    public async Task Testing_without_saved_configuration_does_not_create_it()
    {
        using var f = new Fixture();
        await f.Service.TestAsync(20, 7, "alpha", default);
        Assert.Null(await f.Repository.GetAsync(20, default));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("ALPHA")]
    public async Task Unlisted_schema_is_rejected_without_guessing_case(string schema)
    {
        using var f = new Fixture();
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.TestAsync(20, 7, schema, default));
        Assert.Equal(AccountPlanVp6Error.SchemaNotListed, ex.Error);
        Assert.Equal(new[] { "organizations" }, f.Client.Trace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creation_always_validates_and_audit_comes_from_server(bool enabled)
    {
        using var f = new Fixture();
        var result = await f.Service.SaveAsync(20, 7, Request(" alpha ", enabled), default);
        Assert.Equal("alpha", result.SchemaName);
        Assert.Equal(enabled, result.Enabled);
        Assert.Equal(f.Clock.Now, result.CreatedAt);
        Assert.Equal(f.Clock.Now, result.UpdatedAt);
        Assert.Equal(7, result.UpdatedByUserId);
        Assert.Equal(3, f.Client.Calls);
        Assert.Single(await f.Db.AccountPlanVp6Integrations.ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Changing_schema_validates_even_when_disabled(bool enabled)
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var result = await f.Service.SaveAsync(20, 7, Request("beta", enabled), default);
        Assert.Equal("beta", result.SchemaName);
        Assert.Equal(3, f.Client.Calls);
        Assert.Equal(f.Clock.Now.AddDays(-1), result.CreatedAt);
        Assert.Equal(f.Clock.Now, result.UpdatedAt);
    }

    [Fact]
    public async Task Reactivation_revalidates_access()
    {
        using var f = new Fixture();
        await f.SeedConfiguration(false);
        Assert.True((await f.Service.SaveAsync(20, 7, Request("alpha", true), default)).Enabled);
        Assert.Equal(3, f.Client.Calls);
    }

    [Fact]
    public async Task Disable_and_repeated_identical_puts_work_offline_and_are_idempotent()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        f.Client.Failure = new Vp6Exception(Vp6Error.Unavailable);
        var disabled = await f.Service.SaveAsync(20, 7, Request("alpha", false), default);
        Assert.False(disabled.Enabled);
        Assert.Equal("alpha", disabled.SchemaName);
        f.Clock.Now = f.Clock.Now.AddMinutes(1);
        var repeated = await f.Service.SaveAsync(20, 7, Request(" alpha ", false), default);
        Assert.Equivalent(disabled, repeated);
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task Unchanged_enabled_configuration_also_saves_offline()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var before = await f.Service.GetAsync(20, 7, default);
        f.Client.Failure = new Vp6Exception(Vp6Error.Unavailable);
        Assert.Equivalent(before, await f.Service.SaveAsync(20, 7, Request("alpha", true), default));
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData(Vp6Error.Authentication)]
    [InlineData(Vp6Error.Configuration)]
    [InlineData(Vp6Error.Authorization)]
    [InlineData(Vp6Error.Timeout)]
    [InlineData(Vp6Error.Unavailable)]
    [InlineData(Vp6Error.InvalidResponse)]
    public async Task External_failure_preserves_every_saved_field(Vp6Error error)
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var before = await f.Service.GetAsync(20, 7, default);
        f.Client.VersionFailure = new Vp6Exception(error);
        var ex = await Assert.ThrowsAsync<Vp6Exception>(() => f.Service.SaveAsync(20, 7, Request("beta", true), default));
        Assert.Equal(error, ex.Error);
        Assert.Equivalent(before, await f.Service.GetAsync(20, 7, default));
    }

    [Fact]
    public async Task Two_companies_can_share_a_schema()
    {
        using var f = new Fixture();
        await f.Service.SaveAsync(20, 7, Request("alpha", true), default);
        await f.Service.SaveAsync(21, 7, Request("alpha", true), default);
        Assert.Equal(2, await f.Db.AccountPlanVp6Integrations.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_change_during_external_validation_returns_conflict(bool initiallyExists)
    {
        using var f = new Fixture();
        if (initiallyExists) await f.SeedConfiguration();
        f.Client.OnVersions = async () =>
        {
            using var other = f.NewContext();
            var row = await other.AccountPlanVp6Integrations.FindAsync(20);
            if (row is null) { row = new AccountPlanVp6Integration { AccountPlanId = 20, CreatedAt = f.Clock.Now }; other.Add(row); }
            row.SchemaName = "concurrent";
            row.UpdatedAt = f.Clock.Now;
            row.UpdatedByUserId = 8;
            await other.SaveChangesAsync();
        };
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.SaveAsync(20, 7, Request("beta", true), default));
        Assert.Equal(AccountPlanVp6Error.Conflict, ex.Error);
        var after = await f.Repository.GetAsync(20, default);
        Assert.Equal("concurrent", after!.SchemaName);
        Assert.Equal(8, after.UpdatedByUserId);
    }

    [Fact]
    public async Task Concurrent_identical_create_returns_existing_row_without_duplicate()
    {
        using var f = new Fixture();
        f.Client.OnVersions = () => f.SeedConfiguration();
        var result = await f.Service.SaveAsync(20, 7, Request("alpha", true), default);
        Assert.Equal(f.Clock.Now.AddDays(-1), result.UpdatedAt);
        Assert.Single(await f.Db.AccountPlanVp6Integrations.ToListAsync());
    }

    [Fact]
    public async Task Permission_is_rechecked_after_network_before_write()
    {
        using var f = new Fixture();
        f.Client.OnVersions = async () =>
        {
            using var other = f.NewContext();
            var access = await other.CompanyUsers.SingleAsync(x => x.CompanyId == 20);
            access.PermissionId = 2;
            await other.SaveChangesAsync();
        };
        var ex = await Assert.ThrowsAsync<AccountPlanVp6Exception>(() => f.Service.SaveAsync(20, 7, Request("alpha", true), default));
        Assert.Equal(AccountPlanVp6Error.Forbidden, ex.Error);
        Assert.Null(await f.Repository.GetAsync(20, default));
    }

    [Fact]
    public async Task Cancellation_during_external_validation_leaves_database_untouched()
    {
        using var f = new Fixture();
        await f.SeedConfiguration();
        var before = await f.Service.GetAsync(20, 7, default);
        using var cts = new CancellationTokenSource();
        f.Client.OnVersions = () => { cts.Cancel(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.SaveAsync(20, 7, Request("beta", true), cts.Token));
        Assert.Equivalent(before, await f.Service.GetAsync(20, 7, default));
        Assert.Equal(cts.Token, f.Client.LastToken);
    }

    [Theory]
    [InlineData(401, Vp6Error.Authentication, 502)]
    [InlineData(403, Vp6Error.Authorization, 502)]
    [InlineData(503, Vp6Error.Unavailable, 503)]
    public async Task Controller_maps_external_errors_without_challenging_mrp_session(int upstream, Vp6Error error, int status)
    {
        using var f = new Fixture();
        f.Client.VersionFailure = new Vp6Exception(error, (HttpStatusCode)upstream);
        var controller = f.Controller();
        var response = Assert.IsType<ObjectResult>(await controller.Test(20, new() { SchemaName = "alpha" }, default));
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("Vp6" + error, Assert.IsType<ProblemDetails>(response.Value).Extensions["code"]);
    }

    [Fact]
    public async Task Controller_uses_authenticated_claim_for_audit_and_rejects_missing_identity()
    {
        using var f = new Fixture();
        var anonymous = new AccountPlanVp6IntegrationController(f.Service, NullLogger<AccountPlanVp6IntegrationController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.Equal(401, Assert.IsType<ObjectResult>(await anonymous.Get(20, default)).StatusCode);
        Assert.Equal(0, f.Client.Calls);
        var response = Assert.IsType<OkObjectResult>(await f.Controller().Save(20, Request("alpha", true), default));
        Assert.Equal(7, Assert.IsType<AccountPlanVp6Configuration>(response.Value).UpdatedByUserId);
    }

    [Fact]
    public async Task Unexpected_errors_do_not_expose_internal_details()
    {
        using var f = new Fixture();
        f.Client.Failure = new InvalidOperationException("sensitive-internal-details");
        var result = Assert.IsType<ObjectResult>(await f.Controller().Test(20, new() { SchemaName = "alpha" }, default));
        Assert.Equal(500, result.StatusCode);
        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        Assert.DoesNotContain("sensitive-internal-details", json);
        Assert.Contains("AccountPlanVp6InternalError", json);
    }

    [Fact]
    public void Sql_server_model_has_company_pk_foreign_keys_and_no_schema_uniqueness()
    {
        using var db = new CoreServiceDbContext(new DbContextOptionsBuilder<CoreServiceDbContext>()
            .UseSqlServer("Server=(local);Database=MetadataOnly;Integrated Security=True").Options);
        var model = db.Model.FindEntityType(typeof(AccountPlanVp6Integration))!;
        Assert.Equal("AccountPlanId", Assert.Single(model.FindPrimaryKey()!.Properties).Name);
        Assert.Equal("AccountPlanVp6Integration", model.GetTableName());
        Assert.False(model.FindProperty("SchemaName")!.IsNullable);
        Assert.DoesNotContain(model.GetIndexes(), x => x.IsUnique && x.Properties.Any(p => p.Name == "SchemaName"));
        Assert.Equal(2, model.GetForeignKeys().Count());
        Assert.Contains(model.GetForeignKeys(), x => x.PrincipalEntityType.ClrType == typeof(AccountPlansModel));
        Assert.All(model.GetForeignKeys(), x => Assert.Equal(DeleteBehavior.NoAction, x.DeleteBehavior));
        var sql = db.Database.GenerateCreateScript();
        Assert.Contains("CREATE TABLE [dbo].[AccountPlanVp6Integration]", sql);
        Assert.Contains("PRIMARY KEY ([AccountPlanId])", sql);
    }

    private static async Task Invoke(Fixture f, string operation)
    {
        switch (operation)
        {
            case "get": await f.Service.GetAsync(20, 7, default); break;
            case "organizations": await f.Service.GetOrganizationsAsync(20, 7, default); break;
            case "test": await f.Service.TestAsync(20, 7, "beta", default); break;
            default: await f.Service.SaveAsync(20, 7, Request("beta", true), default); break;
        }
    }
    private static AccountPlanVp6SaveRequest Request(string schema, bool enabled, long? branchId = 4) => new() { SchemaName = schema, Enabled = enabled, BranchIds = branchId.HasValue ? [branchId.Value] : [] };
    private static void AssertSnapshot(AccountPlanVp6Integration a, AccountPlanVp6Integration b)
    {
        Assert.Equal(a.BranchIds, b.BranchIds);
        Assert.Equal((a.AccountPlanId, a.SchemaName, a.Enabled, a.CreatedAt, a.UpdatedAt, a.UpdatedByUserId),
            (b.AccountPlanId, b.SchemaName, b.Enabled, b.CreatedAt, b.UpdatedAt, b.UpdatedByUserId));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DbContextOptions<CoreServiceDbContext> options;
        public CoreServiceDbContext Db { get; }
        public AccountPlanVp6IntegrationRepository Repository { get; }
        public FakeVp6 Client { get; } = new();
        public Clock Clock { get; } = new();
        public AccountPlanVp6IntegrationService Service { get; }
        public Fixture(int permission = 1)
        {
            options = new DbContextOptionsBuilder<CoreServiceDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
            Db = NewContext();
            Db.Groups.Add(new GroupModel { Id = 10, Name = "Group", BusinessEntityId = 1 });
            foreach (var companyId in new[] { 20, 21 })
            {
                Db.Companies.Add(new CompanyModel { Id = companyId, Name = "Company", GroupId = 10, BusinessEntityId = 1 });
                Db.AccountPlans.Add(new AccountPlansModel { Id = companyId, GroupId = 10, CompanyId = companyId });
                if (permission != 0) Db.CompanyUsers.Add(new CompanyUserModel
                    { UserId = 7, GroupId = 10, CompanyId = companyId, PermissionId = permission });
            }
            Db.AccountPlans.Add(new AccountPlansModel { Id = 40, GroupId = 10 });
            Db.SubCompanies.AddRange(
                new SubCompanyModel { Id = 30, Name = "Branch A", CompanyId = 20, BusinessEntityId = 1 },
                new SubCompanyModel { Id = 31, Name = "Branch B", CompanyId = 20, BusinessEntityId = 1 },
                new SubCompanyModel { Id = 32, Name = "Branch C", CompanyId = 21, BusinessEntityId = 1 });
            Db.AccountPlans.AddRange(
                new AccountPlansModel { Id = 41, GroupId = 10, CompanyId = 20, SubCompanyId = 30 },
                new AccountPlansModel { Id = 42, GroupId = 10, CompanyId = 20, SubCompanyId = 31 },
                new AccountPlansModel { Id = 43, GroupId = 10, CompanyId = 21, SubCompanyId = 32 });
            Db.SaveChanges();
            Db.ChangeTracker.Clear();
            Repository = new AccountPlanVp6IntegrationRepository(Db);
            Service = new AccountPlanVp6IntegrationService(Repository, Client, Clock);
        }
        public CoreServiceDbContext NewContext() => new(options);
        public async Task SeedConfiguration(bool enabled = true, long? branchId = 4)
        {
            using var db = NewContext();
            db.AccountPlanVp6Integrations.Add(new AccountPlanVp6Integration { AccountPlanId = 20, SchemaName = "alpha", Enabled = enabled, BranchIds = branchId.HasValue ? [branchId.Value] : [],
                CreatedAt = Clock.Now.AddDays(-1), UpdatedAt = Clock.Now.AddDays(-1), UpdatedByUserId = 8 });
            await db.SaveChangesAsync();
        }
        public AccountPlanVp6IntegrationController Controller() => new(Service, NullLogger<AccountPlanVp6IntegrationController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("userId", "7"), new Claim(ClaimTypes.Role, "Admin") }, "Test")) } }
        };
        public void Dispose() => Db.Dispose();
    }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 3, 20, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class FakeVp6 : IVp6Client
    {
        public Task<Vp6BranchPage> GetBranchesPageAsync(string schema, int page = 1, int pageSize = 1000, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastToken = cancellationToken;
            Trace.Add($"branches:{schema}:{page}:{pageSize}");
            if (Failure is not null) throw Failure;
            return Task.FromResult(new Vp6BranchPage(0, null, null, 0, Array.Empty<Vp6Branch>()));
        }
        public List<string> Trace { get; } = new();
        public int Calls => Trace.Count;
        public int VersionCount { get; set; } = 3;
        public Exception? Failure { get; set; }
        public Exception? VersionFailure { get; set; }
        public Func<Task>? OnVersions { get; set; }
        public CancellationToken LastToken { get; private set; }
        public Task<IReadOnlyList<Vp6Organization>> GetOrganizationsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastToken = cancellationToken;
            Trace.Add("organizations");
            if (Failure is not null) throw Failure;
            return Task.FromResult<IReadOnlyList<Vp6Organization>>(new[] { new Vp6Organization("alpha", "Empresa alpha"), new Vp6Organization("beta", "Empresa beta") });
        }
        public async Task<IReadOnlyList<Vp6Version>> GetVersionsAsync(string schema, CancellationToken cancellationToken = default)
        {
            LastToken = cancellationToken;
            Trace.Add("versions:" + schema);
            if (VersionFailure is not null) throw VersionFailure;
            if (OnVersions is not null) await OnVersions();
            cancellationToken.ThrowIfCancellationRequested();
            return Enumerable.Range(1, VersionCount).Select(x => new Vp6Version { Id = x }).ToList();
        }
        public Exception? BranchFailure { get; set; }
        public Task<IReadOnlyList<Vp6Branch>> GetBranchesAsync(string schema, CancellationToken cancellationToken = default)
        {
            LastToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            Trace.Add("all-branches:" + schema);
            if (BranchFailure is not null) throw BranchFailure;
            return Task.FromResult<IReadOnlyList<Vp6Branch>>(new[] { new Vp6Branch { Id = 4 }, new Vp6Branch { Id = schema == "alpha" ? 5 : 6 } });
        }
        public Task<IReadOnlyList<Vp6CostCenter>> GetCostCentersAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Vp6DreQuery? LastDreQuery { get; private set; }
        public string? LastDreSchema { get; private set; }
        public Task<Vp6DreResponse> GetDreAsync(string schema, Vp6DreQuery query, CancellationToken cancellationToken = default)
        {
            LastDreQuery = query;
            LastDreSchema = schema;
            return Task.FromResult(new Vp6DreResponse { Meses = [], Linhas = [] });
        }
    }
}
