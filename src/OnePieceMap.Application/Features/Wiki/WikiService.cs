using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnePieceMap.Application.Common;
using OnePieceMap.Application.Common.Exceptions;
using OnePieceMap.Application.Common.Resilience;
using OnePieceMap.Application.Features.CharacterVersions;
using OnePieceMap.Domain.Entities;
using OnePieceMap.Infrastructure.Data;

namespace OnePieceMap.Application.Features.Wiki;

// Read-only, optimized for the frontend (project_overview.md §9, backend-planning.md §5.2).
public class WikiService(
    AppDbContext context,
    CharacterVersionService characterVersionService,
    IWikiReadPipeline? readPipeline = null)
{
    private static readonly string[] SagasTags = ["wiki", "wiki:sagas"];
    private static readonly string[] ArcsTags = ["wiki", "wiki:arcs"];
    private static readonly string[] MapTags = ["wiki", "wiki:map"];
    private static readonly string[] IslandsTags = ["wiki", "wiki:islands"];
    private static readonly string[] CharactersTags = ["wiki", "wiki:characters"];

    private readonly IWikiReadPipeline _readPipeline = readPipeline ?? DirectWikiReadPipeline.Instance;

    private static string NormalizeLocale(string? locale) =>
        string.IsNullOrWhiteSpace(locale) ? LocaleResolver.DefaultLocale : locale.Trim().ToLowerInvariant();

    public async Task<IEnumerable<WikiSagaDto>> GetSagasAsync(string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var cacheKey = $"wiki:sagas:{normalizedLocale}";

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            SagasTags,
            async token =>
            {
                var sagas = await context.Sagas.OrderBy(s => s.Order).ToListAsync(token);

                return sagas.Select(s => new WikiSagaDto(
                    s.Id, LocaleResolver.Resolve(s.Name, s.Translations, normalizedLocale, t => t.Name), s.Slug, s.Order)).ToList();
            },
            ct);
    }

    public async Task<IEnumerable<WikiArcDto>> GetArcsAsync(int? sagaId, string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var sagaSegment = sagaId?.ToString(CultureInfo.InvariantCulture) ?? "all";
        var cacheKey = $"wiki:arcs:{sagaSegment}:{normalizedLocale}";

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            ArcsTags,
            async token =>
            {
                var query = context.Arcs.Include(a => a.Saga).AsQueryable();

                if (sagaId is not null)
                {
                    query = query.Where(a => a.SagaId == sagaId);
                }

                // GlobalOrder, not Order: without a sagaId filter this list spans sagas, where
                // Order repeats per saga and would interleave arcs out of chronological order.
                var arcs = await query.OrderBy(a => a.GlobalOrder).ToListAsync(token);

                return arcs.Select(a => new WikiArcDto(
                    a.Id, LocaleResolver.Resolve(a.Name, a.Translations, normalizedLocale, t => t.Name), a.Slug, a.Order, a.GlobalOrder,
                    a.SagaId, LocaleResolver.Resolve(a.Saga.Name, a.Saga.Translations, normalizedLocale, t => t.Name), a.Saga.Slug, a.Saga.Order)).ToList();
            },
            ct);
    }

    // RN11: the map loads every island ever revealed in one shot (no arcId filter), each
    // carrying FirstAppearanceGlobalOrder so the frontend can filter locally while scrubbing
    // a timeline without a network request per movement. Heavy content (events, resolved
    // character versions) stays gated behind GetIslandDetailsAsync's arcId requirement — RN08.
    public async Task<IEnumerable<WikiMapItemDto>> GetMapAsync(string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var cacheKey = $"wiki:map:{normalizedLocale}";

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            MapTags,
            async token =>
            {
                var islands = await context.Islands
                    .Where(i => !i.OnRoute || i.ArcIslands.Any())
                    .Select(i => new
                    {
                        i.Id, i.Slug, i.Name, i.Translations, i.ThumbnailUrl, i.ModelUrl,
                        i.CoordinateX, i.CoordinateY, i.CoordinateZ, i.RotationY, i.Scale, i.OnRoute,
                        // RN14: a place off the route was never a secret. 0 comes before every arc.
                        FirstAppearanceGlobalOrder = i.OnRoute ? i.ArcIslands.Min(ai => ai.Arc.GlobalOrder) : 0
                    })
                    .OrderBy(i => i.FirstAppearanceGlobalOrder)
                    .ThenBy(i => i.Id)
                    .ToListAsync(token);

                return islands.Select(i => new WikiMapItemDto(
                    i.Id, i.Slug, LocaleResolver.Resolve(i.Name, i.Translations, normalizedLocale, t => t.Name), i.ThumbnailUrl, i.ModelUrl,
                    new CoordinatesDto(i.CoordinateX, i.CoordinateY, i.CoordinateZ),
                    i.RotationY, i.Scale, i.FirstAppearanceGlobalOrder, i.OnRoute)).ToList();
            },
            ct);
    }

    // RN08 (arcId required — enforced by the controllers via a non-nullable query param).
    // Used by GET /islands/{id}/details, where the caller already holds an id.
    public async Task<IslandDetailsDto> GetIslandDetailsAsync(int islandId, int arcId, string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var cacheKey = string.Create(CultureInfo.InvariantCulture, $"wiki:island:id:{islandId}:arc:{arcId}:{normalizedLocale}");

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            IslandsTags,
            async token =>
            {
                var island = await context.Islands.FindAsync([islandId], token)
                    ?? throw new NotFoundException($"Island {islandId} not found.");

                return await BuildIslandDetailsAsync(island, arcId, normalizedLocale, token);
            },
            ct);
    }

    // Slug variant for GET /wiki/islands/{slug}/details: the public routes are
    // addressed by slug so URLs stay readable and stable, ids stay internal.
    public async Task<IslandDetailsDto> GetIslandDetailsBySlugAsync(string slug, int arcId, string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var cacheKey = string.Create(CultureInfo.InvariantCulture, $"wiki:island:slug:{slug}:arc:{arcId}:{normalizedLocale}");

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            IslandsTags,
            async token =>
            {
                var island = await context.Islands.FirstOrDefaultAsync(i => i.Slug == slug, token)
                    ?? throw new NotFoundException($"Island '{slug}' not found.");

                return await BuildIslandDetailsAsync(island, arcId, normalizedLocale, token);
            },
            ct);
    }

    private async Task<IslandDetailsDto> BuildIslandDetailsAsync(Island island, int arcId, string locale, CancellationToken ct)
    {
        var islandId = island.Id;

        var activeArc = await context.Arcs.FirstOrDefaultAsync(a => a.Id == arcId, ct)
            ?? throw new NotFoundException($"Arc {arcId} not found.");

        var islandName = LocaleResolver.Resolve(island.Name, island.Translations, locale, t => t.Name);
        var islandDescription = LocaleResolver.Resolve(island.Description, island.Translations, locale, t => t.Description);

        // RN09: every visit the journey has already reached, not just the arc that happens to
        // be active. An island passed at arc 3 keeps showing what happened there once the reader
        // is at arc 6 — only later visits stay hidden. GlobalOrder, never Order (§8).
        var visits = await context.ArcIslands
            .Include(ai => ai.Arc)
            .Where(ai => ai.IslandId == islandId && ai.Arc.GlobalOrder <= activeArc.GlobalOrder)
            .ToListAsync(ct);

        if (visits.Count == 0)
        {
            return new IslandDetailsDto(island.Id, islandName, islandDescription, [], [], island.OnRoute);
        }

        var visitById = visits.ToDictionary(v => v.Id);
        var visitIds = visitById.Keys.ToList();

        var events = await context.Events
            .Where(e => visitIds.Contains(e.ArcIslandId))
            .ToListAsync(ct);

        // Chronological across visits: the arc's absolute position first, then the island's
        // place in that arc's route, then the event's own order within the visit.
        var told = events
            .OrderBy(e => visitById[e.ArcIslandId].Arc.GlobalOrder)
            .ThenBy(e => visitById[e.ArcIslandId].Order)
            .ThenBy(e => e.Order)
            .ToList();

        var eventSummaries = told
            .Select(e =>
            {
                var arc = visitById[e.ArcIslandId].Arc;

                return new EventSummaryDto(
                    e.Id,
                    LocaleResolver.Resolve(e.Title, e.Translations, locale, t => t.Title),
                    LocaleResolver.Resolve(e.Description, e.Translations, locale, t => t.Description),
                    e.Type.ToString(), e.Order,
                    arc.Id, LocaleResolver.Resolve(arc.Name, arc.Translations, locale, t => t.Name), arc.GlobalOrder);
            })
            .ToList();

        var eventIds = told.Select(e => e.Id).ToList();

        var participations = await context.EventParticipants
            .Where(ep => eventIds.Contains(ep.EventId))
            .Select(ep => new { ep.EventId, ep.CharacterVersion.CharacterId })
            .ToListAsync(ct);

        // As they come into the story here. Those who come in together go by the roster (Seed/characters.json),
        // that starts with Luffy. Left to the database, the order changed from one to another.
        var characterIds = participations
            .GroupBy(p => p.CharacterId)
            .OrderBy(own => own.Min(p => eventIds.IndexOf(p.EventId)))
            .ThenBy(own => own.Key)
            .Select(own => own.Key);

        var characters = new List<CharacterAppearanceDto>();
        foreach (var characterId in characterIds)
        {
            // RN05: show the character's version effective at this arc, not necessarily
            // the exact version recorded on the event's participation.
            var effective = await characterVersionService.GetEffectiveVersionAsync(characterId, arcId, locale, ct);
            if (effective is null)
            {
                continue;
            }

            var characterInfo = await context.Characters
                .Where(c => c.Id == characterId)
                .Select(c => new { c.Name, c.Slug, c.Translations })
                .FirstAsync(ct);

            var characterName = LocaleResolver.Resolve(characterInfo.Name, characterInfo.Translations, locale, t => t.Name);

            characters.Add(new CharacterAppearanceDto(
                characterId, characterInfo.Slug, characterName, effective.Alias, effective.Epithet,
                effective.Bounty, effective.Status, effective.Faction, effective.ImageUrl, effective.ImageCredit));
        }

        return new IslandDetailsDto(island.Id, islandName, islandDescription, eventSummaries, characters, island.OnRoute);
    }

    // Slug variant for GET /wiki/characters/{slug}/details: same public/readable-URL
    // reasoning as GetIslandDetailsBySlugAsync.
    public async Task<CharacterDetailsDto> GetCharacterDetailsBySlugAsync(string slug, int arcId, string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var cacheKey = string.Create(CultureInfo.InvariantCulture, $"wiki:character:{slug}:arc:{arcId}:{normalizedLocale}");

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            CharactersTags,
            async token =>
            {
                var character = await context.Characters.FirstOrDefaultAsync(c => c.Slug == slug, token)
                    ?? throw new NotFoundException($"Character '{slug}' not found.");

                var activeArc = await context.Arcs.FirstOrDefaultAsync(a => a.Id == arcId, token)
                    ?? throw new NotFoundException($"Arc {arcId} not found.");

                // RN09-style accumulation applied to CharacterVersion instead of Event: every version
                // whose Arc.GlobalOrder the reader has already reached, not just the one currently
                // effective (that's RN05, used elsewhere for a single resolved version) — the carousel
                // shows the character's revealed history so far.
                var versions = await context.CharacterVersions
                    .Include(cv => cv.Arc)
                    .Include(cv => cv.Faction)
                    .Where(cv => cv.CharacterId == character.Id && cv.Arc.GlobalOrder <= activeArc.GlobalOrder)
                    .OrderBy(cv => cv.Arc.GlobalOrder)
                    .ToListAsync(token);

                var versionDtos = versions.Select(v => new CharacterVersionDetailsDto(
                    v.Id,
                    LocaleResolver.Resolve(v.Alias, v.Translations, normalizedLocale, t => t.Alias),
                    LocaleResolver.Resolve(v.Epithet, v.Translations, normalizedLocale, t => t.Epithet),
                    v.Bounty, v.Status.ToString(),
                    LocaleResolver.Resolve(v.Faction.Name, v.Faction.Translations, normalizedLocale, t => t.Name),
                    v.ImageUrl, v.ImageCredit,
                    LocaleResolver.Resolve(v.Description, v.Translations, normalizedLocale, t => t.Description),
                    v.Arc.Id, LocaleResolver.Resolve(v.Arc.Name, v.Arc.Translations, normalizedLocale, t => t.Name), v.Arc.GlobalOrder)).ToList();

                var characterName = LocaleResolver.Resolve(character.Name, character.Translations, normalizedLocale, t => t.Name);

                return new CharacterDetailsDto(character.Id, characterName, character.Slug, versionDtos);
            },
            ct);
    }

    // Slug variant for GET /wiki/arcs/{slug}/details: same public/readable-URL reasoning
    // as GetIslandDetailsBySlugAsync/GetCharacterDetailsBySlugAsync.
    public async Task<ArcDetailsDto> GetArcDetailsBySlugAsync(string slug, int arcId, string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var cacheKey = string.Create(CultureInfo.InvariantCulture, $"wiki:arc:{slug}:arc:{arcId}:{normalizedLocale}");

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            ArcsTags,
            async token =>
            {
                var arc = await context.Arcs.Include(a => a.Saga).FirstOrDefaultAsync(a => a.Slug == slug, token)
                    ?? throw new NotFoundException($"Arc '{slug}' not found.");

                var activeArc = await context.Arcs.FirstOrDefaultAsync(a => a.Id == arcId, token)
                    ?? throw new NotFoundException($"Arc {arcId} not found.");

                // RN09, applied to the arc's own identity rather than a child collection: an arc
                // further along than the reader has reached doesn't exist for them yet — the same
                // 404 as a genuinely missing slug, so nothing about a future arc (not even that
                // this page exists) leaks.
                if (arc.GlobalOrder > activeArc.GlobalOrder)
                {
                    throw new NotFoundException($"Arc '{slug}' not found.");
                }

                var arcName = LocaleResolver.Resolve(arc.Name, arc.Translations, normalizedLocale, t => t.Name);
                var sagaName = LocaleResolver.Resolve(arc.Saga.Name, arc.Saga.Translations, normalizedLocale, t => t.Name);

                var islands = await context.ArcIslands
                    .Include(ai => ai.Island)
                    // RN14: a place that was only talked about in this arc isn't one of its stops.
                    .Where(ai => ai.ArcId == arc.Id && ai.Island.OnRoute)
                    .OrderBy(ai => ai.Order)
                    .Select(ai => ai.Island)
                    .ToListAsync(token);

                var islandSummaries = islands.Select(i => new ArcIslandSummaryDto(
                    i.Id, i.Slug, LocaleResolver.Resolve(i.Name, i.Translations, normalizedLocale, t => t.Name), i.ThumbnailUrl)).ToList();

                // Versions introduced/updated in this specific arc (CharacterVersion.ArcId == arc.Id)
                // — not CharacterVersionService's "effective as of an arc" resolution (RN05), which
                // answers a different question (which version is current), not "who's new here".
                var versions = await context.CharacterVersions
                    .Include(cv => cv.Character)
                    .Include(cv => cv.Faction)
                    .Where(cv => cv.ArcId == arc.Id)
                    .OrderBy(cv => cv.CharacterId)
                    .ToListAsync(token);

                var characters = versions.Select(v => new CharacterAppearanceDto(
                    v.CharacterId, v.Character.Slug,
                    LocaleResolver.Resolve(v.Character.Name, v.Character.Translations, normalizedLocale, t => t.Name),
                    LocaleResolver.Resolve(v.Alias, v.Translations, normalizedLocale, t => t.Alias),
                    LocaleResolver.Resolve(v.Epithet, v.Translations, normalizedLocale, t => t.Epithet),
                    v.Bounty, v.Status.ToString(),
                    LocaleResolver.Resolve(v.Faction.Name, v.Faction.Translations, normalizedLocale, t => t.Name),
                    v.ImageUrl, v.ImageCredit)).ToList();

                return new ArcDetailsDto(arc.Id, arcName, arc.Slug, arc.SagaId, sagaName, islandSummaries, characters);
            },
            ct);
    }

    // Slug variant for GET /wiki/sagas/{slug}/details: same public/readable-URL reasoning
    // as GetIslandDetailsBySlugAsync/GetCharacterDetailsBySlugAsync.
    public async Task<SagaDetailsDto> GetSagaDetailsBySlugAsync(string slug, int arcId, string? locale = null, CancellationToken ct = default)
    {
        var normalizedLocale = NormalizeLocale(locale);
        var cacheKey = string.Create(CultureInfo.InvariantCulture, $"wiki:saga:{slug}:arc:{arcId}:{normalizedLocale}");

        return await _readPipeline.ExecuteAsync(
            cacheKey,
            SagasTags,
            async token =>
            {
                var saga = await context.Sagas.Include(s => s.Arcs).FirstOrDefaultAsync(s => s.Slug == slug, token)
                    ?? throw new NotFoundException($"Saga '{slug}' not found.");

                var activeArc = await context.Arcs.FirstOrDefaultAsync(a => a.Id == arcId, token)
                    ?? throw new NotFoundException($"Arc {arcId} not found.");

                var sagaName = LocaleResolver.Resolve(saga.Name, saga.Translations, normalizedLocale, t => t.Name);

                // RN09: only arcs the reader has already reached — same accumulation rule as
                // everywhere else, applied here to which of the saga's arcs are visible.
                var arcSummaries = saga.Arcs
                    .Where(a => a.GlobalOrder <= activeArc.GlobalOrder)
                    .OrderBy(a => a.GlobalOrder)
                    .Select(a => new SagaArcSummaryDto(
                        a.Id, a.Slug, LocaleResolver.Resolve(a.Name, a.Translations, normalizedLocale, t => t.Name), a.GlobalOrder)).ToList();

                return new SagaDetailsDto(saga.Id, sagaName, saga.Slug, arcSummaries);
            },
            ct);
    }
}
