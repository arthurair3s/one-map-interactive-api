using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using OnePieceMap.Api.Controllers;

namespace OnePieceMap.Api.Conventions;

// Leaves only what the site reads: the GETs of WikiController. The API has no login yet, so whoever can reach
// a write can use it, and the CRUD reads go straight to the database, without the cache and the timeout the
// wiki has. Without the action there's no route to call, and it isn't listed in Scalar either. A controller
// added later stays out until it's let in here, and an action that names no method would answer to all of
// them, so it goes too.
public class ReadOnlyConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers.ToList())
        {
            if (controller.ControllerType != typeof(WikiController))
            {
                application.Controllers.Remove(controller);
                continue;
            }

            foreach (var action in controller.Actions.Where(action => !action.Selectors.All(OnlyReads)).ToList())
            {
                controller.Actions.Remove(action);
            }
        }
    }

    private static bool OnlyReads(SelectorModel selector)
    {
        var methods = selector.ActionConstraints.OfType<HttpMethodActionConstraint>().SelectMany(c => c.HttpMethods).ToList();

        return methods.Count > 0 && methods.All(HttpMethods.IsGet);
    }
}
