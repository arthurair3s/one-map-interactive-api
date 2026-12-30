using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.RateLimiting;

namespace OnePieceMap.Api.Resilience;

// Applies the default "wiki-details" rate-limiting policy to every GET controller action
// that does not already declare an explicit [EnableRateLimiting] or [DisableRateLimiting].
public sealed class DefaultReadRateLimitingConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            var controllerHasExplicitPolicy = HasExplicitRateLimitingAttribute(controller.Attributes);

            foreach (var action in controller.Actions)
            {
                if (!IsReadAction(action))
                {
                    continue;
                }

                if (controllerHasExplicitPolicy || HasExplicitRateLimitingAttribute(action.Attributes))
                {
                    continue;
                }

                action.Selectors
                    .ToList()
                    .ForEach(selector => selector.EndpointMetadata.Add(
                        new EnableRateLimitingAttribute(ResiliencePolicies.WikiDetails)));
            }
        }
    }

    private static bool HasExplicitRateLimitingAttribute(IReadOnlyList<object> attributes) =>
        attributes.Any(attr => attr is EnableRateLimitingAttribute or DisableRateLimitingAttribute);

    private static bool IsReadAction(ActionModel action) =>
        action.Selectors.Count > 0 &&
        action.Selectors.All(selector =>
        {
            var methods = selector.ActionConstraints
                .OfType<HttpMethodActionConstraint>()
                .SelectMany(c => c.HttpMethods)
                .ToList();

            return methods.Count > 0 && methods.All(HttpMethods.IsGet);
        });
}
