using _2___Application._1_Services.Integrations.Vp6;
using Microsoft.AspNetCore.Mvc;

namespace ConsultarMRP.API.Controllers;

internal static class Vp6Problems
{
    internal static ObjectResult From(Vp6Exception exception)
    {
        // A VP6 401/403 must never challenge the MRP session.
        var status = exception.Error switch
        {
            Vp6Error.Timeout => StatusCodes.Status504GatewayTimeout,
            Vp6Error.Unavailable or Vp6Error.Configuration => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status502BadGateway
        };
        var problem = new ProblemDetails { Status = status, Title = exception.Message };
        problem.Extensions["code"] = "Vp6" + exception.Error;
        problem.Extensions["vp6Error"] = exception.Error.ToString();
        if (exception.TransportError.HasValue) problem.Extensions["vp6TransportError"] = exception.TransportError.Value.ToString();
        if (exception.StatusCode.HasValue) problem.Extensions["vp6StatusCode"] = (int)exception.StatusCode.Value;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
