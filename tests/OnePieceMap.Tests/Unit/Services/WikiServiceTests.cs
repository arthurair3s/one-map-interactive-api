using OnePieceMap.Application.Common.Exceptions;
using OnePieceMap.Application.Features.CharacterVersions;
using OnePieceMap.Application.Features.Wiki;
using OnePieceMap.Domain.Entities;
using OnePieceMap.Domain.Enums;

namespace OnePieceMap.Tests.Unit.Services;

// RN09: island details carry every visit the journey has already reached — filtered by
// Arc.GlobalOrder <= the active arc's GlobalOrder, not by an exact arc match. An island
// passed earlier keeps showing what happened there; only later visits stay hidden.
public class WikiServiceTests
{
    // Loguetown is visited twice on purpose: once early (GlobalOrder 3) and once late
    // (GlobalOrder 9), which is the only shape that tells "<=" apart from both "==" and
    // "everything".
    private static async Task<(WikiService Service, int[] ArcIds)> SeedAsync()
    {
        var context = TestDbContextFactory.Create();

        var saga = new Saga { Name = "East Blue", Slug = "east-blue", Order = 1 };
        context.Sagas.Add(saga);
        await context.SaveChangesAsync();

        var arcs = new[]
        {
            new Arc { SagaId = saga.Id, Name = "Romance Dawn", Slug = "romance-dawn", Order = 1, GlobalOrder = 1 },
            new Arc { SagaId = saga.Id, Name = "Syrup Village", Slug = "syrup-village", Order = 2, GlobalOrder = 3 },
            new Arc { SagaId = saga.Id, Name = "Arlong Park", Slug = "arlong-park", Order = 3, GlobalOrder = 6 },
            new Arc { SagaId = saga.Id, Name = "Loguetown", Slug = "loguetown-arc", Order = 4, GlobalOrder = 9 },
        };
        context.Arcs.AddRange(arcs);
        await context.SaveChangesAsync();

        var island = new Island
        {
            Name = "Loguetown", Slug = "loguetown", Description = "The town of the beginning and the end.",
            ModelUrl = "", ThumbnailUrl = "/loguetown.png", Scale = 1, IsActive = true
        };
        context.Islands.Add(island);
        await context.SaveChangesAsync();

        var firstVisit = new ArcIsland { ArcId = arcs[1].Id, IslandId = island.Id, Order = 1 };
        var secondVisit = new ArcIsland { ArcId = arcs[3].Id, IslandId = island.Id, Order = 1 };
        context.ArcIslands.AddRange(firstVisit, secondVisit);
        await context.SaveChangesAsync();

        context.Events.AddRange(
            new Event
            {
                ArcIslandId = firstVisit.Id, Title = "Usopp joins the crew",
                Description = "...", Type = EventType.Lore, Order = 1
            },
            new Event
            {
                ArcIslandId = secondVisit.Id, Title = "Luffy is nearly executed",
                Description = "...", Type = EventType.Combat, Order = 1
            });
        await context.SaveChangesAsync();

        var service = new WikiService(context, new CharacterVersionService(context));

        return (service, arcs.Select(a => a.Id).ToArray());
    }

    [Fact]
    public async Task GetIslandDetailsBySlug_AtALaterArc_StillShowsTheEarlierVisit()
    {
        var (service, arcIds) = await SeedAsync();

        // Arlong Park (GlobalOrder 6) — past Syrup Village, before Loguetown.
        var result = await service.GetIslandDetailsBySlugAsync("loguetown", arcIds[2]);

        var titles = result.Events.Select(e => e.Title).ToArray();
        Assert.Equal(["Usopp joins the crew"], titles);
    }

    [Fact]
    public async Task GetIslandDetailsBySlug_AtTheLastArc_AccumulatesEveryVisitInOrder()
    {
        var (service, arcIds) = await SeedAsync();

        var result = await service.GetIslandDetailsBySlugAsync("loguetown", arcIds[3]);

        var events = result.Events.ToArray();
        Assert.Equal(["Usopp joins the crew", "Luffy is nearly executed"], events.Select(e => e.Title));
        // Each event names the visit it belongs to, so a mixed list stays readable.
        Assert.Equal([3, 9], events.Select(e => e.ArcGlobalOrder));
        Assert.Equal(["Syrup Village", "Loguetown"], events.Select(e => e.ArcName));
    }

    [Fact]
    public async Task GetIslandDetailsBySlug_BeforeTheFirstVisit_StaysEmpty()
    {
        var (service, arcIds) = await SeedAsync();

        // Romance Dawn (GlobalOrder 1) — the reader hasn't reached this island yet.
        var result = await service.GetIslandDetailsBySlugAsync("loguetown", arcIds[0]);

        Assert.Empty(result.Events);
        Assert.Empty(result.Characters);
        // The island itself is not a secret (RN09's deliberate exception) — only what happens on it.
        Assert.Equal("Loguetown", result.Name);
    }

    // RN05 and RN12, for all the characters at once: each in its latest version so far, in the reader's language.
    [Fact]
    public async Task GetIslandDetailsBySlug_ShowsEachCharacterInItsOwnEffectiveVersion()
    {
        var context = TestDbContextFactory.Create();
        var faction = new Faction { Name = "Straw Hat Pirates", Slug = "straw-hats", Translations = new() { ["pt"] = new("Piratas do Chapéu de Palha") } };
        var saga = new Saga { Name = "East Blue", Slug = "east-blue", Order = 1 };
        var arcs = Enumerable.Range(1, 3).Select(n => new Arc { Saga = saga, Name = $"Arc {n}", Slug = $"arc-{n}", Order = n, GlobalOrder = n }).ToArray();
        var visit = new ArcIsland { Arc = arcs[0], Order = 1, Island = new Island { Name = "Baratie", Slug = "baratie", Description = "...", ModelUrl = "", ThumbnailUrl = "" } };
        var luffy = new Character { Name = "Luffy", Slug = "luffy" };
        var zoro = new Character { Name = "Zoro", Slug = "zoro" };
        CharacterVersion Version(Character character, Arc arc, string alias) => new()
        {
            Character = character, Arc = arc, Faction = faction, Alias = alias, Epithet = "", ImageUrl = "", Description = "...",
            Translations = new() { ["pt"] = new($"{alias} (pt)", "", "...") }
        };
        var zoroAtFirst = Version(zoro, arcs[0], "zoro-1");
        var luffyAtFirst = Version(luffy, arcs[0], "luffy-1");
        // The latest is saved before the middle one, and Luffy's third is still ahead of the reader.
        context.CharacterVersions.AddRange(
            Version(luffy, arcs[2], "luffy-3"), Version(luffy, arcs[1], "luffy-2"), luffyAtFirst, zoroAtFirst);
        context.Events.Add(new Event
        {
            ArcIsland = visit, Title = "The duel", Description = "...", Type = EventType.Combat, Order = 1,
            Participants = [new() { CharacterVersion = zoroAtFirst }, new() { CharacterVersion = luffyAtFirst }]
        });
        await context.SaveChangesAsync();
        var service = new WikiService(context, new CharacterVersionService(context));

        var atSecondArc = await service.GetIslandDetailsBySlugAsync("baratie", arcs[1].Id, "pt");

        Assert.Equal(["luffy-2 (pt)", "zoro-1 (pt)"], atSecondArc.Characters.Select(c => c.Alias).Order());
        Assert.All(atSecondArc.Characters, c => Assert.Equal("Piratas do Chapéu de Palha", c.Faction));
    }

    // Left to the database, the order changed from one to another, and the first card with it.
    [Fact]
    public async Task GetIslandDetailsBySlug_ListsCharactersAsTheyComeIntoTheStory()
    {
        var context = TestDbContextFactory.Create();
        var faction = new Faction { Name = "Straw Hat Pirates", Slug = "straw-hats" };
        var arc = new Arc { Name = "Baratie", Slug = "baratie-arc", Order = 1, GlobalOrder = 1, Saga = new Saga { Name = "East Blue", Slug = "east-blue", Order = 1 } };
        var visit = new ArcIsland { Arc = arc, Order = 1, Island = new Island { Name = "Baratie", Slug = "baratie", Description = "...", ModelUrl = "", ThumbnailUrl = "" } };
        // In the order of the roster, which decides between those who come in together.
        var versions = new[] { "Luffy", "Zoro", "Mihawk", "Sanji" }.Select(name => new CharacterVersion
        {
            Character = new Character { Name = name, Slug = name.ToLowerInvariant() }, Arc = arc, Faction = faction,
            Alias = name, Epithet = "", ImageUrl = "", Description = "..."
        }).ToArray();
        context.CharacterVersions.AddRange(versions);
        await context.SaveChangesAsync();
        var (luffy, zoro, mihawk, sanji) = (versions[0], versions[1], versions[2], versions[3]);

        // Saved last to first: what counts is the place in the story, not in the table.
        context.Events.AddRange(
            Event("The duel", 2, luffy, zoro, mihawk),
            Event("The cook", 1, sanji));
        await context.SaveChangesAsync();

        var result = await new WikiService(context, new CharacterVersionService(context)).GetIslandDetailsBySlugAsync("baratie", arc.Id);

        Assert.Equal(["Sanji", "Luffy", "Zoro", "Mihawk"], result.Characters.Select(c => c.Name));

        Event Event(string title, int order, params CharacterVersion[] who) => new()
        {
            ArcIsland = visit, Title = title, Description = "...", Type = EventType.Combat, Order = order,
            Participants = [.. who.Select(version => new EventParticipant { CharacterVersion = version })]
        };
    }

    // RN14: a place the journey never sails to. Known from the start, but what's told about it waits for its arc.
    private static async Task<(WikiService Service, int[] ArcIds)> SeedOffRouteAsync()
    {
        var context = TestDbContextFactory.Create();

        var saga = new Saga { Name = "East Blue", Slug = "east-blue", Order = 1 };
        context.Sagas.Add(saga);
        await context.SaveChangesAsync();

        var arcs = new[]
        {
            new Arc { SagaId = saga.Id, Name = "Baratie", Slug = "baratie", Order = 1, GlobalOrder = 4 },
            new Arc { SagaId = saga.Id, Name = "Arlong Park", Slug = "arlong-park", Order = 2, GlobalOrder = 5 },
        };
        context.Arcs.AddRange(arcs);

        var stop = new Island { Name = "Cocoyasi Village", Slug = "cocoyasi-village", Description = "...", ModelUrl = "", ThumbnailUrl = "", IsActive = true };
        var talkedAbout = new Island { Name = "Oykot Kingdom", Slug = "oykot", Description = "...", ModelUrl = "", ThumbnailUrl = "", IsActive = true, OnRoute = false };
        var neverMentioned = new Island { Name = "Yotsuba Island", Slug = "yotsuba", Description = "...", ModelUrl = "", ThumbnailUrl = "", IsActive = true, OnRoute = false };
        var forgotten = new Island { Name = "Draft", Slug = "draft", Description = "...", ModelUrl = "", ThumbnailUrl = "", IsActive = true };
        context.Islands.AddRange(stop, talkedAbout, neverMentioned, forgotten);
        await context.SaveChangesAsync();

        var mention = new ArcIsland { ArcId = arcs[1].Id, IslandId = talkedAbout.Id, Order = 2 };
        context.ArcIslands.AddRange(new ArcIsland { ArcId = arcs[1].Id, IslandId = stop.Id, Order = 1 }, mention);
        await context.SaveChangesAsync();

        context.Events.Add(new Event { ArcIslandId = mention.Id, Title = "Two Girls on the Battlefield", Description = "...", Type = EventType.Lore, Order = 1 });
        await context.SaveChangesAsync();

        return (new WikiService(context, new CharacterVersionService(context)), arcs.Select(a => a.Id).ToArray());
    }

    [Fact]
    public async Task GetMap_KnowsPlacesOffTheRouteFromTheStart()
    {
        var (service, _) = await SeedOffRouteAsync();

        var map = (await service.GetMapAsync()).ToDictionary(i => i.Slug);

        Assert.Equal((0, false), (map["oykot"].FirstAppearanceGlobalOrder, map["oykot"].OnRoute));
        Assert.Equal((0, false), (map["yotsuba"].FirstAppearanceGlobalOrder, map["yotsuba"].OnRoute));
        Assert.Equal((5, true), (map["cocoyasi-village"].FirstAppearanceGlobalOrder, map["cocoyasi-village"].OnRoute));
        // On the route but in no arc: still being written, and it stays out.
        Assert.False(map.ContainsKey("draft"));
    }

    [Fact]
    public async Task GetIslandDetailsBySlug_OffTheRoute_TellsEachThingOnlyInItsArc()
    {
        var (service, arcIds) = await SeedOffRouteAsync();

        Assert.Empty((await service.GetIslandDetailsBySlugAsync("oykot", arcIds[0])).Events);

        var told = await service.GetIslandDetailsBySlugAsync("oykot", arcIds[1]);
        Assert.Equal(["Two Girls on the Battlefield"], told.Events.Select(e => e.Title));
        Assert.False(told.OnRoute);
    }

    [Fact]
    public async Task GetArcDetailsBySlug_LeavesOutPlacesOnlyTalkedAbout()
    {
        var (service, arcIds) = await SeedOffRouteAsync();

        var arc = await service.GetArcDetailsBySlugAsync("arlong-park", arcIds[1]);

        Assert.Equal(["cocoyasi-village"], arc.Islands.Select(i => i.Slug));
    }

    // Character details apply the same RN09-style "<=" accumulation as island events, but to
    // CharacterVersion — the carousel shows every version reached so far, not just the one
    // currently effective (that's RN05, exercised elsewhere for CharacterVersionService).
    private static async Task<(WikiService Service, int[] ArcIds)> SeedCharacterAsync()
    {
        var context = TestDbContextFactory.Create();

        var saga = new Saga { Name = "East Blue", Slug = "east-blue", Order = 1 };
        context.Sagas.Add(saga);
        await context.SaveChangesAsync();

        var arcs = new[]
        {
            new Arc { SagaId = saga.Id, Name = "Romance Dawn", Slug = "romance-dawn", Order = 1, GlobalOrder = 1 },
            new Arc { SagaId = saga.Id, Name = "Syrup Village", Slug = "syrup-village", Order = 2, GlobalOrder = 3 },
            new Arc { SagaId = saga.Id, Name = "Arlong Park", Slug = "arlong-park", Order = 3, GlobalOrder = 6 },
            new Arc { SagaId = saga.Id, Name = "Loguetown", Slug = "loguetown-arc", Order = 4, GlobalOrder = 9 },
        };
        context.Arcs.AddRange(arcs);
        await context.SaveChangesAsync();

        var faction = new Faction { Name = "Straw Hat Pirates", Slug = "straw-hat-pirates" };
        context.Factions.Add(faction);
        await context.SaveChangesAsync();

        // Translations present but exercised only by the locale-specific test below — most
        // characters never set this (names are usually kept as-is across languages), but the
        // mechanism needs a differing value on hand to prove it resolves at all.
        var character = new Character
        {
            Name = "Nico Robin",
            Slug = "nico-robin",
            Translations = new() { ["pt"] = new CharacterTranslation("Nico Robin (nome de teste)") },
        };
        context.Characters.Add(character);
        await context.SaveChangesAsync();

        // Two versions on purpose, at GlobalOrder 3 and 9 (not consecutive arcs) — the only
        // shape that tells "<=" apart from both "==" and "everything".
        context.CharacterVersions.AddRange(
            new CharacterVersion
            {
                CharacterId = character.Id, ArcId = arcs[1].Id, Alias = "Miss All Sunday",
                Epithet = "Devil Child", Bounty = 79_000_000, Status = CharacterStatus.Alive,
                FactionId = faction.Id, ImageUrl = "/robin-1.png", Description = "..."
            },
            new CharacterVersion
            {
                CharacterId = character.Id, ArcId = arcs[3].Id, Alias = "Nico Robin",
                Epithet = "Devil Child", Bounty = 80_000_000, Status = CharacterStatus.Alive,
                FactionId = faction.Id, ImageUrl = "/robin-2.png", Description = "..."
            });
        await context.SaveChangesAsync();

        var service = new WikiService(context, new CharacterVersionService(context));

        return (service, arcs.Select(a => a.Id).ToArray());
    }

    [Fact]
    public async Task GetCharacterDetailsBySlug_AtALaterArc_StillShowsTheEarlierVersion()
    {
        var (service, arcIds) = await SeedCharacterAsync();

        // Arlong Park (GlobalOrder 6) — past Syrup Village, before Loguetown.
        var result = await service.GetCharacterDetailsBySlugAsync("nico-robin", arcIds[2]);

        var aliases = result.Versions.Select(v => v.Alias).ToArray();
        Assert.Equal(["Miss All Sunday"], aliases);
    }

    [Fact]
    public async Task GetCharacterDetailsBySlug_AtTheLastArc_AccumulatesEveryVersionInOrder()
    {
        var (service, arcIds) = await SeedCharacterAsync();

        var result = await service.GetCharacterDetailsBySlugAsync("nico-robin", arcIds[3]);

        var versions = result.Versions.ToArray();
        Assert.Equal(["Miss All Sunday", "Nico Robin"], versions.Select(v => v.Alias));
        Assert.Equal([3, 9], versions.Select(v => v.ArcGlobalOrder));
        Assert.Equal(["Syrup Village", "Loguetown"], versions.Select(v => v.ArcName));
    }

    [Fact]
    public async Task GetCharacterDetailsBySlug_BeforeTheFirstVersion_StaysEmpty()
    {
        var (service, arcIds) = await SeedCharacterAsync();

        // Romance Dawn (GlobalOrder 1) — the reader hasn't met this character yet.
        var result = await service.GetCharacterDetailsBySlugAsync("nico-robin", arcIds[0]);

        Assert.Empty(result.Versions);
        // The character record itself is not a secret — only which versions have been revealed.
        Assert.Equal("Nico Robin", result.Name);
        Assert.Equal("nico-robin", result.Slug);
    }

    [Fact]
    public async Task GetCharacterDetailsBySlug_WithoutLocale_UsesTheBaseEnglishName()
    {
        var (service, arcIds) = await SeedCharacterAsync();

        var result = await service.GetCharacterDetailsBySlugAsync("nico-robin", arcIds[0]);

        // Most characters never get a translated name (One Piece names are usually kept
        // as-is across languages) — the default/no-locale case must stay the plain name.
        Assert.Equal("Nico Robin", result.Name);
    }

    [Fact]
    public async Task GetCharacterDetailsBySlug_WithALocaleThatHasATranslatedName_UsesIt()
    {
        var (service, arcIds) = await SeedCharacterAsync();

        var result = await service.GetCharacterDetailsBySlugAsync("nico-robin", arcIds[0], locale: "pt");

        Assert.Equal("Nico Robin (nome de teste)", result.Name);
    }

    // Arc/saga detail pages apply the same RN09 accumulation, but to a different subject:
    // an arc's own position against the reader's progress (not a child island's visits),
    // and which of a saga's arcs are visible (not which of an island's visits).
    private static async Task<(WikiService Service, Arc[] Arcs)> SeedArcSagaAsync()
    {
        var context = TestDbContextFactory.Create();

        var saga = new Saga { Name = "East Blue", Slug = "east-blue", Order = 1 };
        context.Sagas.Add(saga);
        await context.SaveChangesAsync();

        var arcs = new[]
        {
            new Arc { SagaId = saga.Id, Name = "Romance Dawn", Slug = "romance-dawn", Order = 1, GlobalOrder = 1 },
            new Arc { SagaId = saga.Id, Name = "Syrup Village", Slug = "syrup-village", Order = 2, GlobalOrder = 3 },
            new Arc { SagaId = saga.Id, Name = "Loguetown", Slug = "loguetown", Order = 3, GlobalOrder = 9 },
        };
        context.Arcs.AddRange(arcs);
        await context.SaveChangesAsync();

        var island = new Island
        {
            Name = "Shells Town", Slug = "shells-town", Description = "...",
            ModelUrl = "", ThumbnailUrl = "/shells-town.png", Scale = 1, IsActive = true
        };
        context.Islands.Add(island);
        await context.SaveChangesAsync();

        context.ArcIslands.Add(new ArcIsland { ArcId = arcs[0].Id, IslandId = island.Id, Order = 1 });
        await context.SaveChangesAsync();

        var faction = new Faction { Name = "Straw Hat Pirates", Slug = "straw-hat-pirates" };
        context.Factions.Add(faction);
        await context.SaveChangesAsync();

        var character = new Character { Name = "Roronoa Zoro", Slug = "roronoa-zoro" };
        context.Characters.Add(character);
        await context.SaveChangesAsync();

        context.CharacterVersions.Add(new CharacterVersion
        {
            CharacterId = character.Id, ArcId = arcs[0].Id, Alias = "Zoro", Epithet = "Pirate Hunter",
            Bounty = 60_000_000, Status = CharacterStatus.Alive, FactionId = faction.Id,
            ImageUrl = "/zoro.png", Description = "..."
        });
        await context.SaveChangesAsync();

        var service = new WikiService(context, new CharacterVersionService(context));

        return (service, arcs);
    }

    [Fact]
    public async Task GetArcDetailsBySlug_ReturnsItsIslandsAndIntroducedCharacters()
    {
        var (service, arcs) = await SeedArcSagaAsync();

        var result = await service.GetArcDetailsBySlugAsync("romance-dawn", arcs[0].Id);

        Assert.Equal("Romance Dawn", result.Name);
        Assert.Equal("East Blue", result.SagaName);
        Assert.Equal(["Shells Town"], result.Islands.Select(i => i.Name));
        Assert.Equal(["Zoro"], result.Characters.Select(c => c.Alias));
    }

    [Fact]
    public async Task GetArcDetailsBySlug_UnknownSlug_ThrowsNotFound()
    {
        var (service, arcs) = await SeedArcSagaAsync();

        await Assert.ThrowsAsync<NotFoundException>(
            () => service.GetArcDetailsBySlugAsync("does-not-exist", arcs[0].Id));
    }

    [Fact]
    public async Task GetArcDetailsBySlug_ArcAheadOfTheReadersProgress_ThrowsNotFound()
    {
        var (service, arcs) = await SeedArcSagaAsync();

        // Loguetown (GlobalOrder 9) hasn't been reached yet at Romance Dawn (GlobalOrder 1).
        await Assert.ThrowsAsync<NotFoundException>(
            () => service.GetArcDetailsBySlugAsync("loguetown", arcs[0].Id));
    }

    [Fact]
    public async Task GetSagaDetailsBySlug_OnlyListsArcsTheReaderHasReached()
    {
        var (service, arcs) = await SeedArcSagaAsync();

        var result = await service.GetSagaDetailsBySlugAsync("east-blue", arcs[1].Id);

        Assert.Equal(["Romance Dawn", "Syrup Village"], result.Arcs.Select(a => a.Name));
    }

    [Fact]
    public async Task GetSagaDetailsBySlug_UnknownSlug_ThrowsNotFound()
    {
        var (service, arcs) = await SeedArcSagaAsync();

        await Assert.ThrowsAsync<NotFoundException>(
            () => service.GetSagaDetailsBySlugAsync("does-not-exist", arcs[0].Id));
    }

    private static async Task<(WikiService Service, Saga FirstSaga, Saga SecondSaga)> SeedArcsAcrossSagasAsync()
    {
        var context = TestDbContextFactory.Create();

        var eastBlue = new Saga
        {
            Name = "East Blue", Slug = "east-blue", Order = 1,
            Translations = new() { ["pt"] = new SagaTranslation("East Blue (PT)") }
        };
        var alabasta = new Saga
        {
            Name = "Alabasta", Slug = "alabasta", Order = 2,
            Translations = new() { ["pt"] = new SagaTranslation("Alabasta (PT)") }
        };
        context.Sagas.AddRange(eastBlue, alabasta);
        await context.SaveChangesAsync();

        context.Arcs.AddRange(
            new Arc
            {
                SagaId = alabasta.Id, Name = "Reverse Mountain", Slug = "reverse-mountain", Order = 1, GlobalOrder = 7,
                Translations = new() { ["pt"] = new ArcTranslation("Montanha Reversa") }
            },
            new Arc
            {
                SagaId = eastBlue.Id, Name = "Romance Dawn", Slug = "romance-dawn", Order = 1, GlobalOrder = 1,
                Translations = new() { ["pt"] = new ArcTranslation("Romance Dawn (PT)") }
            },
            new Arc
            {
                SagaId = eastBlue.Id, Name = "Orange Town", Slug = "orange-town", Order = 2, GlobalOrder = 2
            });
        await context.SaveChangesAsync();

        var service = new WikiService(context, new CharacterVersionService(context));
        return (service, eastBlue, alabasta);
    }

    [Fact]
    public async Task GetArcs_IncludesSagaMetadata_OrderedByGlobalOrderAcrossSagas()
    {
        var (service, eastBlue, alabasta) = await SeedArcsAcrossSagasAsync();

        var arcs = (await service.GetArcsAsync(sagaId: null)).ToArray();

        Assert.Equal([1, 2, 7], arcs.Select(a => a.GlobalOrder));
        Assert.Equal(["romance-dawn", "orange-town", "reverse-mountain"], arcs.Select(a => a.Slug));
        Assert.Equal([eastBlue.Id, eastBlue.Id, alabasta.Id], arcs.Select(a => a.SagaId));
        Assert.Equal(["East Blue", "East Blue", "Alabasta"], arcs.Select(a => a.SagaName));
        Assert.Equal(["east-blue", "east-blue", "alabasta"], arcs.Select(a => a.SagaSlug));
        Assert.Equal([1, 1, 2], arcs.Select(a => a.SagaOrder));
    }

    [Fact]
    public async Task GetArcs_WithLocale_ResolvesArcAndSagaNames()
    {
        var (service, _, _) = await SeedArcsAcrossSagasAsync();

        var arcs = (await service.GetArcsAsync(sagaId: null, locale: "pt")).ToArray();

        var reverseMountain = arcs.Single(a => a.Slug == "reverse-mountain");
        Assert.Equal("Montanha Reversa", reverseMountain.Name);
        Assert.Equal("Alabasta (PT)", reverseMountain.SagaName);
        Assert.Equal("alabasta", reverseMountain.SagaSlug);
    }

    [Fact]
    public async Task GetArcs_WithSagaId_FiltersToThatSaga()
    {
        var (service, _, alabasta) = await SeedArcsAcrossSagasAsync();

        var arcs = (await service.GetArcsAsync(sagaId: alabasta.Id)).ToArray();

        Assert.Single(arcs);
        Assert.Equal("reverse-mountain", arcs[0].Slug);
        Assert.Equal(alabasta.Id, arcs[0].SagaId);
    }
}
