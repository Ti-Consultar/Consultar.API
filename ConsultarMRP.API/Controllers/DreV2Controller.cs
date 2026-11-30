using _2___Application._1_Services.DRE.V2;
using _2___Application._2_Dto_s.DRE.V2;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using _2___Application._1_Services.Integrations.Vp6;

namespace ConsultarMRP.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v2/dre")]
[Produces("application/json")]
public sealed class DreV2Controller : ControllerBase
{
    private readonly DreV2Service _service;

    public DreV2Controller(DreV2Service service)
    {
        _service = service;
    }

    /// <summary>Lista as linhas da DRE do plano, sem valores e sem depender de ano ou lançamentos.</summary>
    [HttpGet("structure")]
    [ProducesResponseType(typeof(DreStructureDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetStructure([FromQuery] int accountPlanId,
        [FromServices] DreStructureService structure, CancellationToken cancellationToken)
    {
        var claim = User.FindFirstValue("userId") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (User.Identity?.IsAuthenticated != true || !int.TryParse(claim, out var userId) || userId <= 0)
            return StructureError(401, "Unauthenticated", "Sessão MRP inválida.");
        try { return Ok(await structure.GetAsync(accountPlanId, userId, cancellationToken)); }
        catch (ArgumentException) { return StructureError(400, "DreInvalidRequest", "accountPlanId deve ser maior que zero."); }
        catch (KeyNotFoundException) { return StructureError(404, "DreAccountPlanNotFound", "Plano não encontrado."); }
        catch (DreV2MappingException)
        { return StructureError(409, "DreStructureNotConfigured", "A estrutura do plano não corresponde ao catálogo da DRE V2."); }
    }

    private static ObjectResult StructureError(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }

    /// <summary>
    /// Retorna a DRE comparativa V2 orientada por linhas e períodos.
    /// </summary>
    /// <remarks>
    /// periods define as colunas; scenarios define realizado, orçado e variação.
    /// source=mrp (padrão) usa dados locais; vp6-budget combina orçamento VP6
    /// com realizado MRP; vp6-full usa ambos os cenários VP6. Não persiste valores.
    /// Sobreposição no De/Para retorna 409 com code=Vp6DreMappingSourceOverlap.
    /// Em cada linha, values é indexado primeiro pelo cenário e depois pelo período.
    /// code é a identidade estável, displayOrder define a ordem visual, parentCode
    /// define a hierarquia e valueType distingue moeda de percentual.
    /// Linhas de classificação incluem os lançamentos já disponíveis no resultado
    /// legado em details.data, também indexados por cenário e período.
    /// Após o período accumulated, a resposta inclui annual-rolling, identificado
    /// por type=rolling e pelo ano consultado. Suas colunas são Orçado, Rolling e
    /// Variação. Rolling projeta o exercício com realizado até o último período
    /// efetivamente disponível e orçamento nos períodos posteriores; Orçado soma
    /// todos os períodos orçados disponíveis no exercício. Rolling pertence apenas
    /// às columns do período annual-rolling e não integra os cenários mensais.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    [ProducesResponseType(typeof(DreV2Response), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Get(
        [FromQuery] int accountPlanId,
        [FromQuery] int year,
        CancellationToken cancellationToken,
        [FromServices] Vp6DreReportService vp6,
        [FromQuery] string source = "mrp")
    {
        try
        {
            Vp6DreReportService.ValidateSource(source);
            if (source != "mrp")
            {
                var claim = User.FindFirstValue("userId") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(claim, out var userId) || userId <= 0)
                    return StructureError(401, "Unauthenticated", "Sessão MRP inválida.");
                return Ok(await vp6.GetAsync(accountPlanId, year, userId, source, cancellationToken));
            }
            return Ok(await _service.GetAsync(accountPlanId, year, cancellationToken));
        }
        catch (Vp6DreMappingException ex) { return StructureError(ex.Status, "Vp6DreMapping" + ex.Code, ex.Message); }
        catch (Vp6Exception ex) { return Vp6Problems.From(ex); }
        catch (KeyNotFoundException) { return StructureError(404, "NotFound", "Plano não encontrado."); }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (DreV2MappingException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Retorna os lançamentos contábeis de uma linha, cenário e período da DRE V2.
    /// Enviar o mesmo source da consulta principal. Cenários VP6 retornam entries vazio.
    /// </summary>
    [HttpGet("rows/{rowCode}/details")]
    [ProducesResponseType(typeof(DreRowDetailsV2Response), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDetails(
        [FromRoute] string rowCode,
        [FromQuery] int accountPlanId,
        [FromQuery] int year,
        [FromQuery] string scenario,
        [FromQuery] string period,
        CancellationToken cancellationToken,
        [FromServices] Vp6DreReportService vp6,
        [FromQuery] string source = "mrp")
    {
        try
        {
            Vp6DreReportService.ValidateSource(source);
            if (source != "mrp")
            {
                var claim = User.FindFirstValue("userId") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(claim, out var userId) || userId <= 0)
                    return StructureError(401, "Unauthenticated", "Sessão MRP inválida.");
                return Ok(await vp6.GetDetailsAsync(accountPlanId, year, userId, source, rowCode, scenario, period, cancellationToken));
            }
            return Ok(await _service.GetDetailsAsync(
                accountPlanId,
                year,
                rowCode,
                scenario,
                period,
                cancellationToken));
        }
        catch (Vp6DreMappingException ex) { return StructureError(ex.Status, "Vp6DreMapping" + ex.Code, ex.Message); }
        catch (Vp6Exception ex) { return Vp6Problems.From(ex); }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (DreV2MappingException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
