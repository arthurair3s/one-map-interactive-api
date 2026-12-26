namespace OnePieceMap.Application.Features.Wiki;

public record ArcDetailsDto(
    int Id, string Name, string Slug, int SagaId, string SagaName,
    IEnumerable<ArcIslandSummaryDto> Islands,
    IEnumerable<CharacterAppearanceDto> Characters);

// Lean island projection for "islands visited in this arc" — not the full WikiMapItemDto
// (no coordinates/model needed here, this isn't the map), and not IslandDetailsDto either
// (that's per-island content, RN09-filtered by visit; here the arc itself already is the
// filter). CharacterAppearanceDto (IslandDetailsDto.cs) is reused as-is for characters.
public record ArcIslandSummaryDto(int Id, string Slug, string Name, string ThumbnailUrl);
