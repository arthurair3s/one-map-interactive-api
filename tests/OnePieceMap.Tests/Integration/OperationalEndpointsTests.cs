using System.Net;
using System.Net.Http.Json;

namespace OnePieceMap.Tests.Integration;

[Collection("Api")]
public class OperationalEndpointsTests(ApiFactoryFixture fixture)
{
    [Fact]
    public async Task GetHealth_ReturnsOk_RegardlessOfDatabase()
    {
        var client = fixture.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetReady_ReturnsOk_WhenDatabaseIsReachable()
    {
        var client = fixture.CreateClient();

        var response = await client.GetAsync("/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetVersion_ReturnsDefaults_WhenNoAppConfigIsSet()
    {
        var client = fixture.CreateClient();

        var version = await client.GetFromJsonAsync<VersionResponse>("/version");

        Assert.NotNull(version);
        Assert.Equal("one-map-interactive-api", version.Name);
        Assert.Equal("dev", version.Version);
    }

    private record VersionResponse(string Name, string Env, string Version);
}
