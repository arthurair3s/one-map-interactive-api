namespace OnePieceMap.Application.Features.Wiki;

public record SagaDetailsDto(int Id, string Name, string Slug, IEnumerable<SagaArcSummaryDto> Arcs);

// RN09-filtered: only arcs the reader has already reached (Arc.GlobalOrder <= the active
// arc's) are included — same accumulation rule as everywhere else, applied here to which
// arcs of the saga are visible instead of which visits of an island.
public record SagaArcSummaryDto(int Id, string Slug, string Name, int GlobalOrder);
