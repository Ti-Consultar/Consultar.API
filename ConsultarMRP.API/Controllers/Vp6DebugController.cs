using System.ComponentModel.DataAnnotations;
using _2___Application._1_Services.Integrations.Vp6;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ConsultarMRP.API.Controllers;

/// <summary>Consultas de diagnóstico VP6, disponíveis apenas em Development.</summary>
[ApiController]
[Authorize]
[Route("api/debug/vp6")]
[Produces("application/json")]
public sealed class Vp6DebugController(IVp6Client client) : ControllerBase
{
    /// <summary>Lista empresas e seus schema_name. Autentica na VP6 automaticamente.</summary>
    [HttpGet("empresas")]
    [ProducesResponseType(typeof(IReadOnlyList<Vp6Organization>), StatusCodes.Status200OK)]
    public Task<IActionResult> Organizations(CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetOrganizationsAsync(cancellationToken));

    /// <summary>Lista versões do schema informado.</summary>
    [HttpGet("versoes")]
    [ProducesResponseType(typeof(IReadOnlyList<Vp6Version>), StatusCodes.Status200OK)]
    public Task<IActionResult> Versions([FromQuery, Required] string schema, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetVersionsAsync(schema, cancellationToken));

    /// <summary>Lista todas as páginas de filiais do schema informado.</summary>
    [HttpGet("filiais")]
    [ProducesResponseType(typeof(IReadOnlyList<Vp6Branch>), StatusCodes.Status200OK)]
    public Task<IActionResult> Branches([FromQuery, Required] string schema, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetBranchesAsync(schema, cancellationToken));

    /// <summary>Lista todas as páginas de centros de custo do schema informado.</summary>
    [HttpGet("centros-custo")]
    [ProducesResponseType(typeof(IReadOnlyList<Vp6CostCenter>), StatusCodes.Status200OK)]
    public Task<IActionResult> CostCenters([FromQuery, Required] string schema, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetCostCentersAsync(schema, cancellationToken));

    /// <summary>Consulta a DRE externa, preservando campos dinâmicos e referências em children.</summary>
    /// <remarks>
    /// Datas: yyyy-MM-dd. Informe um valor de visao confirmado com a VP6.
    /// filial e centro_custo aceitam somente um ID cada; o formato de listas ainda não está confirmado.
    /// Esta consulta não importa orçamento nem altera a DRE do MRP.
    /// </remarks>
    [HttpGet("dre")]
    [ProducesResponseType(typeof(Vp6DreResponse), StatusCodes.Status200OK)]
    public Task<IActionResult> Dre(
        [FromQuery, Required] string schema,
        [FromQuery, BindRequired] long versao,
        [FromQuery(Name = "data_inicio"), BindRequired] DateOnly dataInicio,
        [FromQuery(Name = "data_fim"), BindRequired] DateOnly dataFim,
        [FromQuery, Required] string visao,
        CancellationToken cancellationToken,
        [FromQuery(Name = "incluir_contas")] bool incluirContas = true,
        [FromQuery] long? filial = null,
        [FromQuery(Name = "centro_custo")] long? centroCusto = null,
        [FromQuery(Name = "incluir_ano_anterior")] bool? incluirAnoAnterior = null,
        [FromQuery(Name = "incluir_rateio")] bool? incluirRateio = null) =>
        ExecuteAsync(() => client.GetDreAsync(schema,
            new Vp6DreQuery(versao, dataInicio, dataFim, visao, incluirContas)
            {
                Filial = filial,
                CentroCusto = centroCusto,
                IncluirAnoAnterior = incluirAnoAnterior,
                IncluirRateio = incluirRateio
            }, cancellationToken));

    private async Task<IActionResult> ExecuteAsync<T>(Func<Task<T>> query)
    {
        try { return Ok(await query()); }
        catch (ArgumentException)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Parâmetros inválidos para a consulta VP6.");
        }
        catch (Vp6Exception ex)
        {
            // Upstream 401/403 are not MRP authentication challenges.
            var status = ex.Error switch
            {
                Vp6Error.Timeout => StatusCodes.Status504GatewayTimeout,
                Vp6Error.Unavailable or Vp6Error.Configuration => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status502BadGateway
            };
            var problem = new ProblemDetails { Status = status, Title = ex.Message };
            problem.Extensions["vp6Error"] = ex.Error.ToString();
            if (ex.TransportError.HasValue) problem.Extensions["vp6TransportError"] = ex.TransportError.Value.ToString();
            if (ex.StatusCode.HasValue) problem.Extensions["vp6StatusCode"] = (int)ex.StatusCode.Value;
            return StatusCode(status, problem);
        }
    }
}
