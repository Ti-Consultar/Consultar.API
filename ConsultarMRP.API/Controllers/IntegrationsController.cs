using System.Security.Claims;
using _2___Application._1_Services.Integrations;
using _2___Application._2_Dto_s.Integrations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ConsultarMRP.API.Controllers;

[ApiController]
[Authorize(Roles = "Gestor,Admin,Consultor,Desenvolvedor")]
[Produces("application/json")]
public sealed class IntegrationsController : ControllerBase
{
    private readonly ConsultarIntegrationService _service;
    public IntegrationsController(ConsultarIntegrationService service) => _service = service;

    /// <summary>Lista os provedores e o preenchimento da configuração, sem expor credenciais.</summary>
    [HttpGet("api/integrations")]
    public ActionResult<IReadOnlyList<ConsultarIntegrationProviderResponse>> GetProviders() =>
        Ok(new[] { _service.GetProvider() });

    /// <summary>Consulta a configuração da integração Consultar no cadastro da empresa.</summary>
    [HttpGet("api/Company/{companyId:int}/integrations/consultar")]
    public Task<ActionResult<CompanyConsultarIntegrationResponse>> Get(
        int companyId, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _service.GetAsync(companyId, userId, cancellationToken));

    /// <summary>Salva a parametrização. Campos vazios usam os padrões do appsettings.</summary>
    [HttpPut("api/Company/{companyId:int}/integrations/consultar")]
    public Task<ActionResult<CompanyConsultarIntegrationResponse>> Update(
        int companyId, UpdateConsultarIntegrationRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(userId => _service.UpdateAsync(companyId, userId, request, cancellationToken));

    private async Task<ActionResult<CompanyConsultarIntegrationResponse>> ExecuteAsync(
        Func<int, Task<CompanyConsultarIntegrationResponse>> action)
    {
        var id = User.FindFirstValue("userId") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(id, out var userId) || userId <= 0)
            return Unauthorized();
        try
        {
            return Ok(await action(userId));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized();
        }
    }
}
