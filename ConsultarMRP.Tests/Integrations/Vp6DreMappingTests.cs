using System.Text.Json;
using _2___Application._1_Services.Integrations.Vp6;
using _3_Domain._1_Entities;
using _3_Domain._2_Enum_s;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;
using System.Security.Claims;
using ConsultarMRP.API.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace ConsultarMRP.Tests.Integrations;

public sealed class Vp6DreMappingTests
{
    [Fact]
    public async Task Controller_returns_structured_validation_and_conflict_errors()
    {
        using var f = new Fixture();
        var controller = new Vp6DreMappingController(f.Service, NullLogger<Vp6DreMappingController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("userId", "7")], "Test")) } }
        };
        var current = await f.Service.GetAsync(20, 7, default);
        var invalid = Assert.IsType<ObjectResult>(await controller.Save(20,
            Request(current, new Vp6DreMappingEntry("CONTA", 1, 200)), default));
        Assert.Equal(422, invalid.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(invalid.Value);
        Assert.Equal("Vp6DreMappingValidationFailed", problem.Extensions["code"]);
        Assert.NotNull(problem.Extensions["issues"]);
        var conflict = Assert.IsType<ObjectResult>(await controller.Save(20, new Vp6DreMappingRequest(), default));
        Assert.Equal(409, conflict.StatusCode);
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.Equal(401, Assert.IsType<ObjectResult>(await controller.Get(20, default)).StatusCode);
    }

    [Theory]
    [InlineData(true, "AmbiguousSource")]
    [InlineData(false, "NonLeafSource")]
    public async Task Ambiguous_or_non_leaf_accounts_cannot_be_mapped(bool duplicate, string code)
    {
        using var f = new Fixture();
        f.Client.Response = new Vp6DreResponse { Meses = [], Linhas = duplicate
            ? [new Vp6DreLine { Tipo = "CONTA", Id = 1 }, new Vp6DreLine { Tipo = "CONTA", Id = 1 }]
            : [new Vp6DreLine { Tipo = "CONTA", Id = 1, Children = [JsonSerializer.SerializeToElement(new { tipo = "CONTA", id = 2 })] }] };
        var result = await f.Service.ValidateAsync(20, 7, Request(await f.Service.GetAsync(20, 7, default),
            new Vp6DreMappingEntry("CONTA", 1, 100)), default);
        Assert.False(result.Valid);
        Assert.Contains(result.Issues, x => x.Code == code);
    }

    [Fact]
    public async Task Destination_must_be_dre_and_validation_accepts_partial_coverage_without_writing()
    {
        using var f = new Fixture();
        var state = await f.Service.GetAsync(20, 7, default);
        var invalid = await f.Service.ValidateAsync(20, 7, Request(state, new Vp6DreMappingEntry("CONTA", 1, 300)), default);
        Assert.Contains(invalid.Issues, x => x.Code == "InvalidDestination");
        var valid = await f.Service.ValidateAsync(20, 7, Request(state, new Vp6DreMappingEntry("CONTA", 1, 100)), default);
        Assert.True(valid.Valid);
        Assert.Empty(await f.Db.Vp6DreMappings.ToArrayAsync());
    }

    [Fact]
    public async Task Destination_changed_during_remote_call_is_rejected_before_persisting()
    {
        using var f = new Fixture();
        var state = await f.Service.GetAsync(20, 7, default);
        f.Client.OnDre = async () =>
        {
            var destination = await f.Db.AccountPlanClassification.SingleAsync(x => x.Id == 100);
            destination.TypeClassification = ETypeClassification.Ativo;
            await f.Db.SaveChangesAsync();
        };
        var ex = await Assert.ThrowsAsync<Vp6DreMappingException>(() => f.Service.SaveAsync(20, 7,
            Request(state, new Vp6DreMappingEntry("CONTA", 1, 100)), default));
        Assert.Equal("DestinationChanged", ex.Code);
        Assert.Empty(await f.Db.Vp6DreMappingItems.ToArrayAsync());
    }

    [Fact]
    public async Task Many_sources_share_one_destination_and_replacement_can_edit_and_remove()
    {
        using var f = new Fixture();
        var initial = await f.Service.GetAsync(20, 7, default);
        Assert.Null(initial.Revision);
        Assert.Empty(initial.Items);
        Assert.Equal(0, f.Client.Calls);
        var saved = await f.Service.SaveAsync(20, 7, Request(initial, new Vp6DreMappingEntry("CONTA", 1, 100), new Vp6DreMappingEntry("CONTA", 2, 100)), default);
        Assert.Equal(2, saved.Items.Count);
        Assert.All(saved.Items, x => Assert.Equal(100, x.DestinationClassificationId));
        Assert.All(saved.Items, x => Assert.Equal("Account", x.SourceName));
        Assert.True(f.Client.LastQuery!.IncluirContas);
        Assert.Equal(new long[] { 4, 5 }, f.Client.LastQuery.Filiais);
        var changed = await f.Service.SaveAsync(20, 7, Request(saved, new Vp6DreMappingEntry("CONTA", 1, 101)), default);
        Assert.Equal(101, Assert.Single(changed.Items).DestinationClassificationId);
        Assert.NotEqual(saved.Revision, changed.Revision);
        var calls = f.Client.Calls;
        var cleared = await f.Service.SaveAsync(20, 7, Request(changed), default);
        Assert.Empty(cleared.Items);
        Assert.NotNull(cleared.Revision);
        Assert.Equal(calls, f.Client.Calls);
    }

    [Fact]
    public async Task Validation_is_read_only_and_rejects_duplicate_sources_and_foreign_destinations()
    {
        using var f = new Fixture();
        var current = await f.Service.GetAsync(20, 7, default);
        var result = await f.Service.ValidateAsync(20, 7, Request(current,
            new Vp6DreMappingEntry("CONTA", 1, 100), new Vp6DreMappingEntry("CONTA", 1, 101), new Vp6DreMappingEntry("CONTA", 2, 200)), default);
        Assert.False(result.Valid);
        Assert.Contains(result.Issues, x => x.Code == "DuplicateSource" && x.ItemIndex == 1);
        Assert.Contains(result.Issues, x => x.Code == "InvalidDestination" && x.ItemIndex == 2);
        Assert.Empty(await f.Db.Vp6DreMappings.ToArrayAsync());
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData("DESCONHECIDO", 1, "InvalidSource")]
    [InlineData("GRUPO", 0, "InvalidSource")]
    [InlineData("INDICADOR", -1, "InvalidSource")]
    [InlineData("GRUPO", 999, "SourceNotFound")]
    [InlineData("INDICADOR", 1, "SourceNotFound")]
    [InlineData("CONTA", 999, "SourceNotFound")]
    public async Task Invalid_selection_cannot_be_saved(string type, long id, string code)
    {
        using var f = new Fixture();
        var current = await f.Service.GetAsync(20, 7, default);
        var ex = await Assert.ThrowsAsync<Vp6DreMappingValidationException>(() => f.Service.SaveAsync(20, 7,
            Request(current, new Vp6DreMappingEntry(type, id, 100)), default));
        Assert.Contains(ex.Validation.Issues, x => x.Code == code);
        Assert.Empty(await f.Db.Vp6DreMappingItems.ToArrayAsync());
    }

    [Fact]
    public async Task Groups_and_calculated_nodes_with_children_and_references_can_share_ids_with_accounts()
    {
        using var f = new Fixture();
        f.Client.Response = new Vp6DreResponse { Meses = [], Linhas = [
            new Vp6DreLine { Tipo = "GRUPO", Id = 1, Nome = "Group", Codigo = "G",
                Children = [JsonSerializer.SerializeToElement(new { tipo = "SUBGRUPO", id = 1, nome = "Subgroup", codigo = "S",
                    children = new[] { new { tipo = "CONTA", id = 1, nome = "Account", codigo = "C" } } })] },
            new Vp6DreLine { Tipo = "AGREGADOR", Id = 1, Nome = "Aggregate", Codigo = "A",
                Children = [JsonSerializer.SerializeToElement(1)] },
            new Vp6DreLine { Tipo = "INDICADOR", Id = 1, Nome = "Indicator", Codigo = "I",
                Children = [JsonSerializer.SerializeToElement(1)] }
        ] };
        var request = Request(await f.Service.GetAsync(20, 7, default),
            new Vp6DreMappingEntry("GRUPO", 1, 100), new Vp6DreMappingEntry("SUBGRUPO", 1, 100),
            new Vp6DreMappingEntry("CONTA", 1, 100), new Vp6DreMappingEntry("AGREGADOR", 1, 100),
            new Vp6DreMappingEntry("INDICADOR", 1, 101));
        Assert.True((await f.Service.ValidateAsync(20, 7, request, default)).Valid);
        Assert.Empty(await f.Db.Vp6DreMappingItems.ToArrayAsync());
        var saved = await f.Service.SaveAsync(20, 7, request, default);
        Assert.Equal(5, saved.Items.Count);
        foreach (var (type, name, code) in new[] { ("GRUPO", "Group", "G"), ("SUBGRUPO", "Subgroup", "S"),
            ("CONTA", "Account", "C"), ("AGREGADOR", "Aggregate", "A"), ("INDICADOR", "Indicator", "I") })
        {
            var item = Assert.Single(saved.Items, x => x.SourceType == type);
            Assert.Equal(name, item.SourceName);
            Assert.Equal(code, item.SourceCode);
        }
    }

    [Theory]
    [InlineData("GRUPO")]
    [InlineData("SUBGRUPO")]
    [InlineData("AGREGADOR")]
    [InlineData("INDICADOR")]
    public async Task Groups_and_calculated_nodes_still_require_unique_sources(string type)
    {
        using var f = new Fixture();
        var entry = new Vp6DreMappingEntry(type, 1, 100);
        var current = await f.Service.GetAsync(20, 7, default);
        var duplicate = await f.Service.ValidateAsync(20, 7, Request(current, entry, entry), default);
        Assert.Contains(duplicate.Issues, x => x.Code == "DuplicateSource");
        f.Client.Response = new Vp6DreResponse { Meses = [], Linhas = [
            new Vp6DreLine { Tipo = type, Id = 1 }, new Vp6DreLine { Tipo = type, Id = 1 }] };
        var ambiguous = await f.Service.ValidateAsync(20, 7, Request(current, entry), default);
        Assert.Contains(ambiguous.Issues, x => x.Code == "AmbiguousSource");
    }

    [Fact]
    public async Task Stale_revision_and_changed_integration_do_not_overwrite_saved_mapping()
    {
        using var f = new Fixture();
        var initial = await f.Service.GetAsync(20, 7, default);
        var saved = await f.Service.SaveAsync(20, 7, Request(initial, new Vp6DreMappingEntry("CONTA", 1, 100)), default);
        var ex = await Assert.ThrowsAsync<Vp6DreMappingException>(() => f.Service.SaveAsync(20, 7, Request(initial), default));
        Assert.Equal("Conflict", ex.Code);
        var integration = await f.Db.AccountPlanVp6Integrations.SingleAsync();
        integration.SchemaName = "different";
        await f.Db.SaveChangesAsync();
        var changed = await f.Service.GetAsync(20, 7, default);
        Assert.True(changed.ContextChanged);
        Assert.Single(changed.Items);
        ex = await Assert.ThrowsAsync<Vp6DreMappingException>(() => f.Service.SaveAsync(20, 7, Request(saved), default));
        Assert.Equal("ContextChanged", ex.Code);
        Assert.Single(await f.Db.Vp6DreMappingItems.ToArrayAsync());
    }

    [Fact]
    public async Task Configuration_or_permissions_changed_during_remote_validation_are_rechecked()
    {
        using var f = new Fixture();
        var current = await f.Service.GetAsync(20, 7, default);
        f.Client.OnDre = async () =>
        {
            var permission = await f.Db.CompanyUsers.SingleAsync();
            permission.PermissionId = 2;
            await f.Db.SaveChangesAsync();
        };
        var ex = await Assert.ThrowsAsync<Vp6DreMappingException>(() => f.Service.SaveAsync(20, 7,
            Request(current, new Vp6DreMappingEntry("CONTA", 1, 100)), default));
        Assert.Equal(403, ex.Status);
        Assert.Empty(await f.Db.Vp6DreMappingItems.ToArrayAsync());
    }

    [Theory]
    [InlineData(0, 404)]
    [InlineData(2, 403)]
    public async Task Write_requires_edit_permission_before_external_call(int permission, int status)
    {
        using var f = new Fixture(permission);
        var ex = await Assert.ThrowsAsync<Vp6DreMappingException>(() => f.Service.ValidateAsync(20, 7, new(), default));
        Assert.Equal(status, ex.Status);
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task Destinations_are_real_dre_classifications_independent_of_catalog_and_integration()
    {
        using var f = new Fixture(2);
        f.Db.AccountPlanVp6Integrations.RemoveRange(f.Db.AccountPlanVp6Integrations);
        await f.Db.SaveChangesAsync();
        var destinations = await f.Service.DestinationsAsync(20, 7, default);
        Assert.Equal(new[] { 100, 101 }, destinations.Select(x => x.Id));
        Assert.Equal(0, f.Client.Calls);
    }

    [Fact]
    public async Task External_failure_keeps_existing_mappings()
    {
        using var f = new Fixture();
        var saved = await f.Service.SaveAsync(20, 7, Request(await f.Service.GetAsync(20, 7, default), new Vp6DreMappingEntry("CONTA", 1, 100)), default);
        f.Client.Failure = new Vp6Exception(Vp6Error.Timeout);
        await Assert.ThrowsAsync<Vp6Exception>(() => f.Service.SaveAsync(20, 7, Request(saved, new Vp6DreMappingEntry("CONTA", 2, 101)), default));
        Assert.Equal(saved.Revision, (await f.Service.GetAsync(20, 7, default)).Revision);
        Assert.Equal(1, (await f.Db.Vp6DreMappingItems.SingleAsync()).SourceId);
    }

    [Fact]
    public void Sql_server_model_has_unique_source_but_not_unique_destination_and_revision_concurrency()
    {
        using var db = new CoreServiceDbContext(new DbContextOptionsBuilder<CoreServiceDbContext>()
            .UseSqlServer("Server=(local);Database=MetadataOnly;Integrated Security=True").Options);
        var item = db.Model.FindEntityType(typeof(Vp6DreMappingItem))!;
        Assert.Contains(item.GetIndexes(), x => x.IsUnique && x.Properties.Select(p => p.Name)
            .SequenceEqual(new[] { "AccountPlanId", "SourceType", "SourceId" }));
        Assert.DoesNotContain(item.GetIndexes(), x => x.IsUnique && x.Properties.Any(p => p.Name == "DestinationClassificationId"));
        Assert.True(db.Model.FindEntityType(typeof(Vp6DreMapping))!.FindProperty("Revision")!.IsConcurrencyToken);
        Assert.Contains("CREATE TABLE [dbo].[Vp6DreMappingItem]", db.Database.GenerateCreateScript());
    }

    private static Vp6DreMappingRequest Request(Vp6DreMappingDto current, params Vp6DreMappingEntry[] items) =>
        new() { ContextKey = current.ContextKey, ExpectedRevision = current.Revision, Versao = 2, Items = items };

    private sealed class Fixture : IDisposable
    {
        public CoreServiceDbContext Db { get; } = new(new DbContextOptionsBuilder<CoreServiceDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public FakeClient Client { get; } = new();
        public Vp6DreMappingService Service { get; }
        public Fixture(int permission = 1)
        {
            Db.Groups.Add(new GroupModel { Id = 10, Name = "Group", BusinessEntityId = 1 });
            Db.Companies.Add(new CompanyModel { Id = 20, Name = "Company", GroupId = 10, BusinessEntityId = 1 });
            Db.AccountPlans.Add(new AccountPlansModel { Id = 20, GroupId = 10, CompanyId = 20 });
            if (permission != 0) Db.CompanyUsers.Add(new CompanyUserModel { UserId = 7, GroupId = 10, PermissionId = permission });
            Db.AccountPlanVp6Integrations.Add(new AccountPlanVp6Integration { AccountPlanId = 20, SchemaName = "alpha", Enabled = true, BranchIds = [4, 5] });
            foreach (var id in new[] { 100, 101, 200 }) Db.AccountPlanClassification.Add(new AccountPlanClassification
                { Id = id, AccountPlanId = id == 200 ? 21 : 20, Name = "Custom destination " + id, TypeClassification = ETypeClassification.DRE });
            Db.AccountPlanClassification.Add(new AccountPlanClassification { Id = 300, AccountPlanId = 20, Name = "Asset", TypeClassification = ETypeClassification.Ativo });
            Db.SaveChanges();
            Db.ChangeTracker.Clear();
            Service = new(Db, new AccountPlanAccessRepository(Db), new Vp6DreStructureService(new AccountPlanVp6IntegrationRepository(Db), Client), TimeProvider.System);
        }
        public void Dispose() => Db.Dispose();
    }

    private sealed class FakeClient : IVp6Client
    {
        public int Calls { get; private set; }
        public Vp6DreQuery? LastQuery { get; private set; }
        public Exception? Failure { get; set; }
        public Func<Task>? OnDre { get; set; }
        public Vp6DreResponse? Response { get; set; }
        public async Task<Vp6DreResponse> GetDreAsync(string schema, Vp6DreQuery query, CancellationToken cancellationToken = default)
        {
            Calls++; LastQuery = query;
            if (Failure is not null) throw Failure;
            if (OnDre is not null) await OnDre();
            if (Response is not null) return Response;
            return new Vp6DreResponse { Meses = [], Linhas = [new Vp6DreLine { Tipo = "GRUPO", Id = 1,
                Children = [JsonSerializer.SerializeToElement(new { tipo = "CONTA", id = 1, nome = "Account", codigo = "same" }),
                    JsonSerializer.SerializeToElement(new { tipo = "CONTA", id = 2, nome = "Account", codigo = "same" })] }] };
        }
        public Task<IReadOnlyList<Vp6Organization>> GetOrganizationsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6Version>> GetVersionsAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6Branch>> GetBranchesAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Vp6BranchPage> GetBranchesPageAsync(string schema, int page = 1, int pageSize = 1000, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Vp6CostCenter>> GetCostCentersAsync(string schema, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
