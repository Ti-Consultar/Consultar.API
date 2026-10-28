using System.Text.Json;
using _2___Application._1_Services.Integrations;
using _2___Application._2_Dto_s.Integrations;
using _3_Domain._1_Entities;
using _4_InfraData._1_Context;
using _4_InfraData._1_Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace ConsultarMRP.Tests.Integrations;

public sealed class ConsultarIntegrationServiceTests
{
    [Fact]
    public async Task Update_UsesSchemaAsTenant_WithoutExposingCredentials()
    {
        await using var context = await CreateContext();
        var service = CreateService(context);
        var response = await service.UpdateAsync(1, 10,
            new() { Enabled = true, SchemaName = " automotive " }, default);

        Assert.Equal("automotive", response.EffectiveSchemaName);
        Assert.Equal("automotive", response.EffectiveTenantDomain);
        Assert.False(response.UsesDefaultSchemaName);
        Assert.Equal("configured", response.Status);
        Assert.False(response.ConnectionVerified);
        Assert.True(response.ConnectionConfigured);
        var json = JsonSerializer.Serialize(new { provider = service.GetProvider(), company = response });
        Assert.DoesNotContain("private-password", json);
        Assert.DoesNotContain("private-email", json);
    }

    [Fact]
    public async Task Update_ChangesExistingConfiguration_AndAllowsClearingOverrides()
    {
        await using var context = await CreateContext();
        var service = CreateService(context, "default_schema");
        await service.UpdateAsync(1, 10,
            new() { Enabled = true, SchemaName = "automotive" }, default);
        var result = await service.UpdateAsync(1, 10,
            new() { Enabled = false, SchemaName = " " }, default);

        Assert.Single(await context.CompanyConsultarIntegration.ToListAsync());
        Assert.Null(result.SchemaName);
        Assert.Equal("default_schema", result.EffectiveSchemaName);
        Assert.Equal("default_schema", result.EffectiveTenantDomain);
        Assert.Equal("disabled", result.Status);
    }

    [Fact]
    public async Task MissingCompanyConfiguration_IsDisabledAndDoesNotPersistOnRead()
    {
        await using var context = await CreateContext();
        var result = await CreateService(context).GetAsync(1, 10, default);
        Assert.False(result.Enabled);
        Assert.Equal("disabled", result.Status);
        Assert.Null(result.UpdatedAtUtc);
        Assert.Empty(await context.CompanyConsultarIntegration.ToListAsync());
    }

    [Fact]
    public async Task EnabledConfiguration_RequiresAnEffectiveSchema()
    {
        await using var context = await CreateContext();
        await Assert.ThrowsAsync<ArgumentException>(() => CreateService(context).UpdateAsync(
            1, 10, new() { Enabled = true }, default));
        Assert.Empty(await context.CompanyConsultarIntegration.ToListAsync());
    }

    [Theory]
    [InlineData(false, 10, null, 5)]
    [InlineData(false, 20, null, 5)]
    [InlineData(true, 10, null, 5)]
    [InlineData(false, 10, 99, 5)]
    [InlineData(false, 10, null, 6)]
    public async Task UnlinkedDeletedBranchOnlyOrWrongGroupUser_CannotReadOrWrite(
        bool deleted, int userId, int? subCompanyId, int membershipGroupId)
    {
        await using var context = await CreateContext();
        var membership = await context.CompanyUsers.SingleAsync();
        membership.GroupId = membershipGroupId;
        membership.SubCompanyId = subCompanyId;
        (await context.Companies.SingleAsync()).Deleted = deleted;
        // First case explicitly removes the membership; other cases exercise isolation.
        if (!deleted && userId == 10 && subCompanyId == null && membershipGroupId == 5)
            context.CompanyUsers.Remove(membership);
        await context.SaveChangesAsync();

        var service = CreateService(context);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetAsync(1, userId, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.UpdateAsync(
            1, userId, new() { Enabled = true, SchemaName = "automotive" }, default));
        Assert.Empty(await context.CompanyConsultarIntegration.ToListAsync());
    }

    [Theory]
    [InlineData("invalid schema")]
    [InlineData("schema\r\nx-other: value")]
    public async Task InvalidConfiguration_DoesNotPersist(string schema)
    {
        await using var context = await CreateContext();
        await Assert.ThrowsAsync<ArgumentException>(() => CreateService(context).UpdateAsync(
            1, 10, new() { Enabled = true, SchemaName = schema }, default));
        Assert.Empty(await context.CompanyConsultarIntegration.ToListAsync());
    }

    [Fact]
    public async Task IncompleteProvider_IsReportedAsPending_NotVerified()
    {
        await using var context = await CreateContext();
        var service = CreateService(context, password: "");
        var result = await service.UpdateAsync(1, 10,
            new() { Enabled = true, SchemaName = "automotive" }, default);
        Assert.Equal("pending-configuration", result.Status);
        Assert.False(result.ConnectionConfigured);
        Assert.False(result.ConnectionVerified);
    }

    [Fact]
    public async Task GlobalDisable_TakesPrecedenceOverCompanyEnable()
    {
        await using var context = await CreateContext();
        var result = await CreateService(context, enabled: false).UpdateAsync(1, 10,
            new() { Enabled = true, SchemaName = "automotive" }, default);
        Assert.True(result.Enabled);
        Assert.False(result.ProviderEnabled);
        Assert.Equal("disabled", result.Status);
    }

    [Fact]
    public async Task EnabledConfiguration_UsesDefaultSchemaAsTenant()
    {
        await using var context = await CreateContext();
        var service = CreateService(context, "ceolin");
        var result = await service.UpdateAsync(1, 10, new() { Enabled = true }, default);
        Assert.Equal("ceolin", result.EffectiveSchemaName);
        Assert.Equal("ceolin", result.EffectiveTenantDomain);
        Assert.True(result.UsesDefaultSchemaName);
        Assert.Equal("configured", result.Status);
    }

    [Theory]
    [InlineData("invalid schema")]
    [InlineData("schema\r\nx-other: value")]
    public async Task InvalidDefaultSchema_CannotBeUsedAsTenant(string schema)
    {
        await using var context = await CreateContext();
        var service = CreateService(context, schema);
        Assert.False(service.GetProvider().DefaultSchemaNameConfigured);
        Assert.False((await service.GetAsync(1, 10, default)).ConnectionConfigured);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.UpdateAsync(1, 10, new() { Enabled = true }, default));
        Assert.Empty(await context.CompanyConsultarIntegration.ToListAsync());
    }

    [Fact]
    public async Task CompanySchemas_ResolveSeparateTenants()
    {
        await using var context = await CreateContext();
        context.Companies.Add(new CompanyModel { Id = 2, Name = "Empresa 2", GroupId = 5 });
        context.CompanyUsers.Add(new CompanyUserModel { Id = 2, CompanyId = 2, UserId = 10, GroupId = 5 });
        await context.SaveChangesAsync();
        var service = CreateService(context, "public");
        await service.UpdateAsync(1, 10, new() { Enabled = true, SchemaName = "automotive" }, default);
        await service.UpdateAsync(2, 10, new() { Enabled = true, SchemaName = "ceolin" }, default);
        Assert.Equal("automotive", (await service.GetAsync(1, 10, default)).EffectiveTenantDomain);
        Assert.Equal("ceolin", (await service.GetAsync(2, 10, default)).EffectiveTenantDomain);
        Assert.Equal(2, await context.CompanyConsultarIntegration.CountAsync());
    }

    private static ConsultarIntegrationService CreateService(
        CoreServiceDbContext context, string schema = "", string password = "private-password", bool enabled = true) =>
        new(new CompanyConsultarIntegrationRepository(context),
            new Snapshot(new ConsultarIntegrationOptions
            {
                Enabled = enabled,
                BaseUrl = "https://external.example/api/",
                Email = "private-email",
                Password = password,
                DefaultSchemaName = schema
            }));

    private static async Task<CoreServiceDbContext> CreateContext()
    {
        var context = new CoreServiceDbContext(new DbContextOptionsBuilder<CoreServiceDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), options => options.EnableNullChecks(false))
            .Options);
        context.Companies.Add(new CompanyModel { Id = 1, Name = "Empresa", GroupId = 5 });
        context.CompanyUsers.Add(new CompanyUserModel { Id = 1, CompanyId = 1, UserId = 10, GroupId = 5 });
        await context.SaveChangesAsync();
        return context;
    }

    private sealed class Snapshot(ConsultarIntegrationOptions value) : IOptionsSnapshot<ConsultarIntegrationOptions>
    {
        public ConsultarIntegrationOptions Value => value;
        public ConsultarIntegrationOptions Get(string? name) => value;
    }
}
