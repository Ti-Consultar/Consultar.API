using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace ConsultarMRP.API.Controllers;

// Runs after MVC's default discovery: removes both routes and Swagger descriptions outside Development.
public sealed class Vp6DebugFeatureProvider(bool isDevelopment) : IApplicationFeatureProvider<ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
    {
        if (!isDevelopment)
        {
            var controller = feature.Controllers.FirstOrDefault(type => type.AsType() == typeof(Vp6DebugController));
            if (controller is not null) feature.Controllers.Remove(controller);
        }
    }
}
