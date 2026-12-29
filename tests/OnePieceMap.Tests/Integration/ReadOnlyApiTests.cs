using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OnePieceMap.Application.Features.Wiki;

namespace OnePieceMap.Tests.Integration;

// The API has no login, so what's public only reads. Closed unless somebody opens it on purpose: a
// deployment that says nothing about writes, like production, has to be safe by itself.
[Collection("Api")]
public class ReadOnlyApiTests(ApiFactoryFixture fixture)
{
    // Every route there is, not a list kept by hand: a write endpoint added later is covered too.
    [Fact]
    public void ByDefault_EveryApiRouteOnlyReads()
    {
        var routes = fixture.PublicApi.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("api/v1"))
            .ToList();

        Assert.NotEmpty(routes);
        Assert.All(routes, route => Assert.Equal(["GET"], route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
    }

    [Theory]
    [InlineData("POST", "sagas", HttpStatusCode.MethodNotAllowed)]
    [InlineData("PUT", "sagas/1", HttpStatusCode.MethodNotAllowed)]
    [InlineData("DELETE", "events/1", HttpStatusCode.MethodNotAllowed)]
    // Nothing to read at this address, so without the writes it doesn't exist.
    [InlineData("DELETE", "character-versions/1", HttpStatusCode.NotFound)]
    public async Task ByDefault_WritesAreRefused(string method, string path, HttpStatusCode expected)
    {
        var client = fixture.PublicApi.CreateClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"/api/v1/{path}")
        {
            Content = JsonContent.Create(new { name = "Written by a stranger", slug = "stranger", order = 999 })
        });

        Assert.Equal(expected, response.StatusCode);
        var sagas = await client.GetFromJsonAsync<List<WikiSagaDto>>("/api/v1/wiki/sagas");
        Assert.NotEmpty(sagas!);
        Assert.DoesNotContain(sagas!, saga => saga.Slug == "stranger");
    }

    // What Scalar shows to whoever opens it.
    [Fact]
    public async Task ByDefault_TheReferenceOnlyListsReads()
    {
        var reference = await fixture.PublicApi.CreateClient().GetFromJsonAsync<JsonElement>("/openapi/v1.json");

        var operations = reference.GetProperty("paths").EnumerateObject()
            .Where(path => path.Name.StartsWith("/api/v1"))
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => operation.Name))
            .Distinct();

        Assert.Equal(["get"], operations);
    }
}
