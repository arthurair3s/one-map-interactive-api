using System.Net;
using System.Net.Http.Json;
using OnePieceMap.Application.Features.Characters;
using OnePieceMap.Application.Features.CharacterVersions;
using OnePieceMap.Application.Features.Events;
using OnePieceMap.Application.Features.Wiki;
using OnePieceMap.Domain.Entities;

namespace OnePieceMap.Tests.Integration;

[Collection("Api")]
public class CriticalEndpointsTests(ApiFactoryFixture fixture)
{
    // RN11: /wiki/map returns every seeded island already revealed, each carrying the
    // correct firstAppearanceGlobalOrder, ordered ascending by it. Asserted structurally
    // (not against specific island names/counts) — the real seed content is authored
    // separately (wiki-content skill) and changes independently of this pipeline check.
    [Fact]
    public async Task GetWikiMap_ReturnsIslandsOrderedByFirstAppearanceGlobalOrder()
    {
        var client = fixture.CreateClient();

        var islands = await client.GetFromJsonAsync<List<WikiMapItemDto>>("/api/v1/wiki/map");

        Assert.NotNull(islands);
        Assert.Equal(islands.OrderBy(i => i.FirstAppearanceGlobalOrder).Select(i => i.Id), islands.Select(i => i.Id));
    }

    // Below the first page, or past what a number can hold, used to reach the database and come back as a 500.
    [Theory]
    [InlineData("page=0")]
    [InlineData("page=-3")]
    [InlineData("page=2147483647&pageSize=100")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=-1")]
    [InlineData("pageSize=101")]
    public async Task Lists_WithAPageThatCannotExist_ReturnBadRequest(string query)
    {
        var client = fixture.CreateClient();

        foreach (var list in new[] { "sagas", "islands", "characters", "factions" })
        {
            var response = await client.GetAsync($"/api/v1/{list}?{query}");
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{list}: {(int)response.StatusCode}");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("?page=1&pageSize=100")]
    [InlineData("?page=1000")]
    public async Task Lists_WithAPageThatCanExist_ReturnIt(string query)
    {
        var response = await fixture.CreateClient().GetAsync($"/api/v1/islands{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // RN08: GET /islands/{id}/details without ?arcId= must fail with 400, not fall through
    // to the service layer.
    [Fact]
    public async Task GetIslandDetails_WithoutArcId_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();

        var response = await client.GetAsync("/api/v1/islands/1/details");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // RN08 (same rule, applied to the character wiki endpoint): GET
    // /wiki/characters/{slug}/details without ?arcId= must fail with 400.
    [Fact]
    public async Task GetCharacterDetails_WithoutArcId_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();

        var response = await client.GetAsync("/api/v1/wiki/characters/whoever/details");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // RN07: creating an Event against a non-existent ArcIslandId must fail, not silently
    // create an orphaned row.
    [Fact]
    public async Task CreateEvent_WithNonExistentArcIslandId_ReturnsNotFound()
    {
        var client = fixture.CreateClient();
        var dto = new CreateEventDto(ArcIslandId: 999_999, Title: "Ghost event", Description: "...", Type: "Lore", Order: 1);

        var response = await client.PostAsJsonAsync("/api/v1/events", dto);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetArcs_ReturnsPopulatedSagaFields()
    {
        var client = fixture.CreateClient();

        var arcs = await client.GetFromJsonAsync<List<WikiArcDto>>("/api/v1/wiki/arcs?locale=pt");

        Assert.NotNull(arcs);
        Assert.NotEmpty(arcs);
        Assert.All(arcs, arc =>
        {
            Assert.True(arc.SagaId > 0);
            Assert.False(string.IsNullOrWhiteSpace(arc.SagaName));
            Assert.False(string.IsNullOrWhiteSpace(arc.SagaSlug));
            Assert.True(arc.SagaOrder > 0);
        });
    }

    // RN13: the credit survives the jsonb round trip, and clearing the image takes both away
    // from the public payload (the takedown path).
    [Fact]
    public async Task CharacterVersionImage_RoundTripsCredit_AndCanBeRemoved()
    {
        var client = fixture.CreateClient();
        var arc = (await client.GetFromJsonAsync<List<WikiArcDto>>("/api/v1/wiki/arcs"))!.MinBy(a => a.GlobalOrder)!;
        var slug = $"credit-{Guid.NewGuid():N}";
        var character = await PostAsync<CharacterDto>("/api/v1/characters", new CreateCharacterDto("Credit Test", slug));
        var credit = new ImageCredit("© Someone", "https://example.com/original", "CC BY 4.0");

        var version = await PostAsync<CharacterVersionDto>(
            $"/api/v1/characters/{character.Id}/versions",
            new CreateCharacterVersionDto(arc.Id, "Test", "", null, "Alive", 1, "/test.webp", "...", null, credit));
        Assert.Equal(credit, (await GetVersionAsync()).ImageCredit);

        var removal = await client.PutAsJsonAsync(
            $"/api/v1/character-versions/{version.Id}",
            new UpdateCharacterVersionDto(arc.Id, "Test", "", null, "Alive", 1, "", "..."));
        removal.EnsureSuccessStatusCode();
        var cleared = await GetVersionAsync();
        Assert.Equal("", cleared.ImageUrl);
        Assert.Null(cleared.ImageCredit);

        async Task<T> PostAsync<T>(string url, object body)
        {
            var response = await client.PostAsJsonAsync(url, body);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }

        async Task<CharacterVersionDetailsDto> GetVersionAsync() =>
            (await client.GetFromJsonAsync<CharacterDetailsDto>($"/api/v1/wiki/characters/{slug}/details?arcId={arc.Id}"))!
                .Versions.Single();
    }
}
