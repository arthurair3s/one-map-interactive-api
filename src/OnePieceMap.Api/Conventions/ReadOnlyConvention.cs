using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace OnePieceMap.Api.Conventions;

// Leaves out every action that isn't a plain GET: the API has no login yet, so whoever can reach a write
// can use it. Without the action there's no route to call, and it isn't listed in Scalar either. An action
// that names no method would answer to all of them, so it goes too.
public class ReadOnlyConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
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
