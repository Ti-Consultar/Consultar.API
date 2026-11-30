using System.Security.Claims;
using _2___Application._1_Services.Integrations.Vp6;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ConsultarMRP.API.Controllers;

[ApiController]
[Authorize]
[Route("api/accountplans/{accountPlanId:int}/integrations/vp6/dre/mappings")]
[Produces("application/json")]
public sealed class Vp6DreMappingController(Vp6DreMappingService service, ILogger<Vp6DreMappingController> logger) : ControllerBase
{
    private const string Editors = "Gestor,Admin,Consultor,Desenvolvedor";

    /// <summary>Consulta o De/Para salvo e o contexto atual, sem chamar a VP6.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(Vp6DreMappingDto), 200)]
    public Task<IActionResult> Get(int accountPlanId, CancellationToken ct) => Run(user => service.GetAsync(accountPlanId, user, ct));

    /// <summary>Lista classificações DRE persistidas; independe do catálogo visual V2 e da VP6.</summary>
    [HttpGet("destinations")]
    [ProducesResponseType(typeof(IReadOnlyList<Vp6DreMappingDestinationDto>), 200)]
    public Task<IActionResult> Destinations(int accountPlanId, CancellationToken ct) => Run(user => service.DestinationsAsync(accountPlanId, user, ct));

    /// <summary>Valida a seleção na VP6 e no MRP sem persistir. Índices de erro começam em zero.</summary>
    [Authorize(Roles = Editors)]
    [HttpPost("validate")]
    [ProducesResponseType(typeof(Vp6DreMappingValidationDto), 200)]
    public Task<IActionResult> Validate(int accountPlanId, [FromBody] Vp6DreMappingRequest request, CancellationToken ct) =>
        Run(user => service.ValidateAsync(accountPlanId, user, request, ct));

    /// <summary>Substitui atomicamente todos os vínculos. Items vazio remove os vínculos, mantendo revisão/auditoria.</summary>
    [Authorize(Roles = Editors)]
    [HttpPut]
    [ProducesResponseType(typeof(Vp6DreMappingDto), 200)]
    [ProducesResponseType(typeof(ProblemDetails), 422)]
    [ProducesResponseType(typeof(ProblemDetails), 409)]
    public Task<IActionResult> Save(int accountPlanId, [FromBody] Vp6DreMappingRequest request, CancellationToken ct) =>
        Run(user => service.SaveAsync(accountPlanId, user, request, ct));

    private async Task<IActionResult> Run<T>(Func<int, Task<T>> action)
    {
        var claim = User.FindFirstValue("userId") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (User.Identity?.IsAuthenticated != true || !int.TryParse(claim, out var user) || user <= 0)
            return Failure(401, "Unauthenticated", "Sessão MRP inválida.");
        try { return Ok(await action(user)); }
        catch (Vp6DreMappingException ex) { return Failure(ex.Status, "Vp6DreMapping" + ex.Code, ex.Message); }
        catch (Vp6DreMappingValidationException ex)
        {
            var result = Failure(422, "Vp6DreMappingValidationFailed", "Revise os vínculos informados.");
            ((ProblemDetails)result.Value!).Extensions["issues"] = ex.Validation.Issues;
            return result;
        }
        catch (Vp6Exception ex) { return Vp6Problems.From(ex); }
        catch (AccountPlanVp6Exception ex)
        {
            return Failure(ex.Error == AccountPlanVp6Error.NotFound ? 404 : 409,
                "AccountPlanVp6" + ex.Error, "Não foi possível consultar a estrutura da integração selecionada.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError("Falha no De/Para VP6. Tipo: {ErrorType}; TraceId: {TraceId}", ex.GetType().Name, HttpContext.TraceIdentifier);
            return Failure(500, "Vp6DreMappingInternalError", "Não foi possível concluir a operação.");
        }
    }

    private static ObjectResult Failure(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
