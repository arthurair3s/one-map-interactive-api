using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OnePieceMap.Infrastructure.Data;
using OnePieceMap.Infrastructure.Seed;

namespace OnePieceMap.Tests.Integration;

// The seed runs on every deploy, over the same database the version still online is reading from.
[Collection("Api")]
public class SeedRunnerTests : IAsyncLifetime
{
    private readonly ApiFactoryFixture fixture;

    // The API creates the tables when it starts.
    public SeedRunnerTests(ApiFactoryFixture fixture)
    {
        this.fixture = fixture;
        fixture.CreateClient();
    }

    // The other tests count on a whole seed, whatever happens in here.
    public Task DisposeAsync() => SeedAsync(SeedDirectory);

    public Task InitializeAsync() => SeedAsync(SeedDirectory);

    private static readonly string SeedDirectory = Path.Combine(AppContext.BaseDirectory, "OnePieceMap.Infrastructure", "Seed");

    [Fact]
    public async Task RunAsync_WhileItRuns_ReadersNeverFindTheSiteEmptyOrHalfLoaded()
    {
        var full = await CountAsync();
        var seen = new List<(int, int, int)>();

        var seeding = SeedAsync(SeedDirectory);
        while (!seeding.IsCompleted)
        {
            seen.Add(await CountAsync());
        }
        await seeding;

        Assert.NotEmpty(seen);
        Assert.All(seen, counts => Assert.Equal(full, counts));
        Assert.Equal(full, await CountAsync());
    }

    [Fact]
    public async Task RunAsync_WhenAFileIsWrong_LeavesEverythingAsItWas()
    {
        var before = await IslandsAsync();
        var broken = CopySeedWithABrokenReference();

        await Assert.ThrowsAnyAsync<Exception>(() => SeedAsync(broken));

        Assert.Equal(before, await IslandsAsync());
        Directory.Delete(broken, recursive: true);
    }

    // Two instances may start at the same time.
    [Fact]
    public async Task RunAsync_TwiceAtOnce_TakesTurns_AndTheIdsDontDrift()
    {
        var before = await IslandsAsync();

        await Task.WhenAll(SeedAsync(SeedDirectory), SeedAsync(SeedDirectory));

        Assert.Equal(before, await IslandsAsync());
        Assert.Equal(1, before[0].Id);
    }

    // RN14: these come from Seed/seas, which this project used to leave behind.
    [Fact]
    public async Task RunAsync_LoadsThePlacesOffTheRoute_WithWhatIsToldAboutThem()
    {
        await using var context = CreateContext();

        var told = await context.Islands.Where(i => !i.OnRoute).Select(i => i.ArcIslands.SelectMany(ai => ai.Events).Count()).ToListAsync();

        Assert.NotEmpty(told);
        Assert.Contains(told, events => events > 0);
    }

    private AppDbContext CreateContext() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    private async Task SeedAsync(string directory)
    {
        await using var context = CreateContext();
        await new SeedRunner(context).RunAsync(directory);
    }

    private async Task<(int Islands, int Events, int Characters)> CountAsync()
    {
        await using var context = CreateContext();
        return (await context.Islands.CountAsync(), await context.Events.CountAsync(), await context.Characters.CountAsync());
    }

    private async Task<List<(int Id, string Slug)>> IslandsAsync()
    {
        await using var context = CreateContext();
        return [.. (await context.Islands.OrderBy(i => i.Id).Select(i => new { i.Id, i.Slug }).ToListAsync()).Select(i => (i.Id, i.Slug))];
    }

    // The last thing the last saga loads points to an event that doesn't exist: by then, all the rest is in.
    private static string CopySeedWithABrokenReference()
    {
        var copy = Directory.CreateTempSubdirectory("seed-").FullName;
        foreach (var file in Directory.GetFiles(SeedDirectory, "*.json", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(SeedDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var last = Directory.GetFiles(Path.Combine(copy, "sagas")).MaxBy(file => (int)JsonNode.Parse(File.ReadAllText(file))!["saga"]!["order"]!)!;
        var saga = JsonNode.Parse(File.ReadAllText(last))!;
        saga["eventParticipants"]!.AsArray().Add(new JsonObject { ["eventId"] = 999_999, ["characterVersionId"] = 1 });
        File.WriteAllText(last, saga.ToJsonString());

        return copy;
    }
}
