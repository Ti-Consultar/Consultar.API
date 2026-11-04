using System.Security.Claims;
using _2___Application._1_Services.Integrations.Vp6;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ConsultarMRP.API.Controllers;

[ApiController]
[Authorize]
[Route("api/accountplans/{accountPlanId:int}/integrations/vp6")]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
public sealed class AccountPlanVp6IntegrationController(AccountPlanVp6IntegrationService service, ILogger<AccountPlanVp6IntegrationController> logger) : ControllerBase
{
    private const string Editors = "Gestor,Admin,Consultor,Desenvolvedor";

    /// <summary>Consulta uma página de filiais do schema salvo para o plano, inclusive com integração desabilitada.</summary>
    [Authorize(Roles = Editors)]
    [HttpGet("branches")]
    [ProducesResponseType(typeof(Vp6BranchPage), StatusCodes.Status200OK)]
    public Task<IActionResult> Branches(int accountPlanId, CancellationToken cancellationToken,
        [FromQuery] int page = 1, [FromQuery(Name = "page_size")] int pageSize = 1000, [FromQuery] string? schemaName = null) =>
        ExecuteAsync(userId => service.GetBranchesAsync(accountPlanId, userId, page, pageSize, cancellationToken, schemaName));

    /// <summary>Consulta o vínculo VP6. Configured=false indica ausência de configuração.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(AccountPlanVp6Configuration), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(int accountPlanId, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => service.GetAsync(accountPlanId, userId, cancellationToken));

    /// <summary>Lista organizações disponíveis no perfil VP6 do backend; exige edição do escopo do plano.</summary>
    [Authorize(Roles = Editors)]
    [HttpGet("organizations")]
    [ProducesResponseType(typeof(IReadOnlyList<Vp6Organization>), StatusCodes.Status200OK)]
    public Task<IActionResult> Organizations(int accountPlanId, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => service.GetOrganizationsAsync(accountPlanId, userId, cancellationToken));

    /// <summary>Testa a seleção sem persistir, consultando organizações e versões do tenant.</summary>
    [Authorize(Roles = Editors)]
    [HttpPost("test")]
    [ProducesResponseType(typeof(AccountPlanVp6ConnectionResult), StatusCodes.Status200OK)]
    public Task<IActionResult> Test(int accountPlanId, [FromBody] AccountPlanVp6TestRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => service.TestAsync(accountPlanId, userId, request.SchemaName, cancellationToken));

    /// <summary>Cria ou atualiza o vínculo; valida acesso externo ao criar, trocar schema ou reativar.</summary>
    [Authorize(Roles = Editors)]
    [HttpPut]
    [ProducesResponseType(typeof(AccountPlanVp6Configuration), StatusCodes.Status200OK)]
    public Task<IActionResult> Save(int accountPlanId, [FromBody] AccountPlanVp6SaveRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => service.SaveAsync(accountPlanId, userId, request, cancellationToken));

    private async Task<IActionResult> ExecuteAsync<T>(Func<int, Task<T>> action)
    {
        var claim = User.FindFirstValue("userId") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (User.Identity?.IsAuthenticated != true || !int.TryParse(claim, out var userId) || userId <= 0)
            return Failure(401, "Unauthenticated", "Sessão MRP inválida.");
        try { return Ok(await action(userId)); }
        catch (Vp6Exception ex) { return Vp6Problems.From(ex); }
        catch (AccountPlanVp6Exception ex)
        {
            var (status, title) = ex.Error switch
            {
                AccountPlanVp6Error.NotFound => (404, "Plano não encontrado."),
                AccountPlanVp6Error.BranchRequired => (400, "Selecione uma filial VP6."),
                AccountPlanVp6Error.BranchNotListed => (422, "Filial não listada para o schema VP6 selecionado."),
                AccountPlanVp6Error.NotConfigured => (409, "Configure o schema VP6 do plano antes de consultar filiais."),
                AccountPlanVp6Error.InvalidPagination => (400, "page e page_size devem ser maiores que zero."),
                AccountPlanVp6Error.Forbidden => (403, "Sem permissão de edição do escopo do plano."),
                AccountPlanVp6Error.SchemaNotListed => (422, "Schema não listado para o perfil VP6 configurado."),
                AccountPlanVp6Error.Conflict => (409, "A configuração foi alterada durante a operação. Recarregue e tente novamente."),
                AccountPlanVp6Error.InvalidSchema => (400, "Informe um schema válido."),
                _ => (400, "Informe os campos obrigatórios da configuração.")
            };
            return Failure(status, "AccountPlanVp6" + ex.Error, title);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError("Falha interna na parametrização VP6. Tipo: {ErrorType}; TraceId: {TraceId}.",
                ex.GetType().Name, HttpContext.TraceIdentifier);
            return Failure(500, "AccountPlanVp6InternalError", "Não foi possível concluir a operação.");
        }
    }

    private static ObjectResult Failure(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
