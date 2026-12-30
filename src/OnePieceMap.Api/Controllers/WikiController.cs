using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OnePieceMap.Api.Extensions;
using OnePieceMap.Api.Resilience;
using OnePieceMap.Application.Features.Wiki;

namespace OnePieceMap.Api.Controllers;

// Read-only endpoints optimized for the frontend map (project_overview.md §9).
[ApiController]
[Route("wiki")]
[EnableRateLimiting(ResiliencePolicies.WikiDetails)]
[ServiceFilter(typeof(WikiCacheControlFilter))]
public class WikiController(WikiService service) : ControllerBase
{
    /// <summary>Lean saga list ({id, name, order}) for the saga selector. Accepts <c>?locale=</c> (default <c>en</c>) — RN12.</summary>
    [HttpGet("sagas")]
    [EnableRateLimiting(ResiliencePolicies.WikiBoot)]
    [ProducesResponseType(typeof(IEnumerable<WikiSagaDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<WikiSagaDto>>> GetSagas([FromQuery] string? locale = null)
        => Ok(await service.GetSagasAsync(locale, HttpContext.RequestAborted));

    /// <summary>Lean arc list ({id, name, slug, order, globalOrder, sagaId, sagaName, sagaSlug, sagaOrder}) for the arc selector and timeline, optionally filtered by saga. Accepts <c>?locale=</c> (default <c>en</c>) — RN12.</summary>
    [HttpGet("arcs")]
    [EnableRateLimiting(ResiliencePolicies.WikiBoot)]
    [ProducesResponseType(typeof(IEnumerable<WikiArcDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<WikiArcDto>>> GetArcs([FromQuery] int? sagaId = null, [FromQuery] string? locale = null)
        => Ok(await service.GetArcsAsync(sagaId, locale, HttpContext.RequestAborted));

    /// <summary>All islands ever revealed, each with FirstAppearanceGlobalOrder for client-side timeline filtering — RN11. Accepts <c>?locale=</c> (default <c>en</c>) — RN12.</summary>
    [HttpGet("map")]
    [EnableRateLimiting(ResiliencePolicies.WikiBoot)]
    [ProducesResponseType(typeof(IEnumerable<WikiMapItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<WikiMapItemDto>>> GetMap([FromQuery] string? locale = null)
        => Ok(await service.GetMapAsync(locale, HttpContext.RequestAborted));

    /// <summary>Same as GET /islands/{id}/details, filtered and formatted for direct frontend consumption — RN08. Accepts <c>?locale=</c> (default <c>en</c>) — RN12.</summary>
    [HttpGet("islands/{id:int}/details")]
    [ProducesResponseType(typeof(IslandDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IslandDetailsDto>> GetIslandDetails(int id, [FromQuery] int? arcId, [FromQuery] string? locale = null)
    {
        if (this.RequireQueryParam(arcId, nameof(arcId)) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.GetIslandDetailsAsync(id, arcId!.Value, locale, HttpContext.RequestAborted));
    }

    /// <summary>Island details addressed by slug — what the public frontend routes use, so URLs stay readable. The <c>:int</c> constraint above keeps the two routes unambiguous. RN08, RN12.</summary>
    [HttpGet("islands/{slug}/details")]
    [ProducesResponseType(typeof(IslandDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IslandDetailsDto>> GetIslandDetailsBySlug(string slug, [FromQuery] int? arcId, [FromQuery] string? locale = null)
    {
        if (this.RequireQueryParam(arcId, nameof(arcId)) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.GetIslandDetailsBySlugAsync(slug, arcId!.Value, locale, HttpContext.RequestAborted));
    }

    /// <summary>Character with every CharacterVersion reached so far (Arc.GlobalOrder &lt;= arcId, RN09-style accumulation — not RN05's single effective version), for the version carousel. RN08, RN12.</summary>
    [HttpGet("characters/{slug}/details")]
    [ProducesResponseType(typeof(CharacterDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CharacterDetailsDto>> GetCharacterDetailsBySlug(string slug, [FromQuery] int? arcId, [FromQuery] string? locale = null)
    {
        if (this.RequireQueryParam(arcId, nameof(arcId)) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.GetCharacterDetailsBySlugAsync(slug, arcId!.Value, locale, HttpContext.RequestAborted));
    }

    /// <summary>Arc details addressed by slug: its saga, the islands visited, and the characters introduced/updated in it. An arc further along than <c>arcId</c> has reached returns 404, same as a missing slug. RN08, RN09, RN12.</summary>
    [HttpGet("arcs/{slug}/details")]
    [ProducesResponseType(typeof(ArcDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ArcDetailsDto>> GetArcDetailsBySlug(string slug, [FromQuery] int? arcId, [FromQuery] string? locale = null)
    {
        if (this.RequireQueryParam(arcId, nameof(arcId)) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.GetArcDetailsBySlugAsync(slug, arcId!.Value, locale, HttpContext.RequestAborted));
    }

    /// <summary>Saga details addressed by slug: its arcs, filtered to only the ones the reader has already reached (Arc.GlobalOrder &lt;= arcId). RN08, RN09, RN12.</summary>
    [HttpGet("sagas/{slug}/details")]
    [ProducesResponseType(typeof(SagaDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SagaDetailsDto>> GetSagaDetailsBySlug(string slug, [FromQuery] int? arcId, [FromQuery] string? locale = null)
    {
        if (this.RequireQueryParam(arcId, nameof(arcId)) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.GetSagaDetailsBySlugAsync(slug, arcId!.Value, locale, HttpContext.RequestAborted));
    }
}
