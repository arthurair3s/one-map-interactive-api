using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OnePieceMap.Application.Features.Wiki;

namespace OnePieceMap.Tests.Integration;

// The API has no login, so what's public is the wiki, and only to read. Closed unless somebody opens it on
// purpose: a deployment that says nothing about writes, like production, has to be safe by itself.
[Collection("Api")]
public class ReadOnlyApiTests(ApiFactoryFixture fixture)
{
    // Every route there is, not a list kept by hand: an endpoint added later is covered too.
    [Fact]
    public void ByDefault_EveryApiRouteIsAWikiRead()
    {
        var routes = fixture.PublicApi.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("api/v1"))
            .ToList();

        Assert.NotEmpty(routes);
        Assert.All(routes, route =>
        {
            Assert.StartsWith("api/v1/wiki/", route.RoutePattern.RawText);
            Assert.Equal(["GET"], route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        });
    }

    [Theory]
    [InlineData("wiki/sagas", HttpStatusCode.OK)]
    [InlineData("wiki/map", HttpStatusCode.OK)]
    [InlineData("sagas", HttpStatusCode.NotFound)]
    [InlineData("islands", HttpStatusCode.NotFound)]
    [InlineData("events", HttpStatusCode.NotFound)]
    public async Task ByDefault_OnlyTheWikiCanBeRead(string path, HttpStatusCode expected)
    {
        var response = await fixture.PublicApi.CreateClient().GetAsync($"/api/v1/{path}");

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("POST", "sagas")]
    [InlineData("PUT", "sagas/1")]
    [InlineData("DELETE", "events/1")]
    [InlineData("DELETE", "character-versions/1")]
    public async Task ByDefault_WritesDoNotExist(string method, string path)
    {
        var client = fixture.PublicApi.CreateClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"/api/v1/{path}")
        {
            Content = JsonContent.Create(new { name = "Written by a stranger", slug = "stranger", order = 999 })
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var sagas = await client.GetFromJsonAsync<List<WikiSagaDto>>("/api/v1/wiki/sagas");
        Assert.NotEmpty(sagas!);
        Assert.DoesNotContain(sagas!, saga => saga.Slug == "stranger");
    }

    // What Scalar shows to whoever opens it, where it's turned on.
    [Fact]
    public async Task ByDefault_TheReferenceOnlyListsWikiReads()
    {
        await using var factory = fixture.CreateCustomFactory(new() { ["OpenApi:Enabled"] = "true" });
        var reference = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/openapi/v1.json");

        var paths = reference.GetProperty("paths").EnumerateObject()
            .Where(path => path.Name.StartsWith("/api/v1"))
            .ToList();

        Assert.NotEmpty(paths);
        Assert.All(paths, path =>
        {
            Assert.StartsWith("/api/v1/wiki/", path.Name);
            Assert.Equal(["get"], path.Value.EnumerateObject().Select(operation => operation.Name));
        });
    }
}
