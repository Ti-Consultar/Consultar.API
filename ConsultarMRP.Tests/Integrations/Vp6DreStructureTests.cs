using System.Text.Json;
using _2___Application._1_Services.Integrations.Vp6;
using Xunit;

namespace ConsultarMRP.Tests.Integrations;

public sealed class Vp6DreStructureTests
{
    private static Vp6DreResponse Parse(string json) => JsonSerializer.Deserialize<Vp6DreResponse>(json,
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

    [Fact]
    public void Preserves_order_types_duplicate_codes_missing_ids_and_calculated_references_without_finances()
    {
        var response = Parse("""
            {"meses":[],"linhas":[
              {"tipo":"GRUPO","id":9,"nome":"G","posicao":2,"total_plan":123,"children":[
                {"tipo":"SUBGRUPO","id":9,"nome":"S","children":[
                  {"tipo":"CONTA","id":3,"codigo":"same","2099-01_real":999},
                  {"tipo":"CONTA","id":2,"codigo":"same"}]}]},
              {"tipo":"GRUPO","nome":"Empty"},
              {"tipo":"AGREGADOR","id":9,"format":"currency","children":[9]},
              {"tipo":"INDICADOR","nome":"Margin"}]}
            """);
        var result = Vp6DreStructureHelper.Extract(response, 20, 20, 1, "contabil", true);
        Assert.Equal(new long?[] { 9, null }, result.Groups.Select(n => n.Id));
        var subgroup = Assert.Single(result.Groups[0].Children);
        Assert.Equal((9L, "GRUPO"), (subgroup.ParentId, subgroup.ParentType));
        Assert.Equal(new long?[] { 3, 2 }, subgroup.Children.Select(n => n.Id));
        Assert.All(subgroup.Children, n => Assert.Equal("same", n.Code));
        Assert.Equal(new[] { "AGREGADOR", "INDICADOR" }, result.CalculatedNodes.Select(n => n.Type));
        Assert.Equal(9L, Assert.Single(result.CalculatedNodes[0].ReferenceIds));
        Assert.Null(result.CalculatedNodes[1].Id);
        var json = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("2099", json);
        Assert.DoesNotContain("total_plan", json);
        Assert.DoesNotContain("999", json);
    }

    [Theory]
    [InlineData("{\"meses\":[],\"linhas\":null}")]
    [InlineData("{\"meses\":[],\"linhas\":[null]}")]
    [InlineData("{\"meses\":[],\"linhas\":[{}]}")]
    [InlineData("{\"meses\":[],\"linhas\":[{\"tipo\":\"GRUPO\",\"children\":[true]}]}")]
    public void Invalid_structure_is_a_domain_error(string json)
    {
        Assert.Equal(Vp6Error.InvalidResponse, Assert.Throws<Vp6Exception>(() =>
            Vp6DreStructureHelper.Extract(Parse(json), 20, 20, 1, "contabil", false)).Error);
    }
}
