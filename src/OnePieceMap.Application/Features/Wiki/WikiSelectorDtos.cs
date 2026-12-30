namespace OnePieceMap.Application.Features.Wiki;

// Slug travels with the list so linking to /sagas/{slug} doesn't need a second round-trip
// just to resolve id → slug — same reasoning as WikiMapItemDto.Slug.
public record WikiSagaDto(int Id, string Name, string Slug, int Order);

// GlobalOrder is what the frontend compares against WikiMapItemDto.FirstAppearanceGlobalOrder
// to filter islands while scrubbing the timeline (RN11). Order is saga-local and must not be
// used for chronology — see backend-planning.md §8.
public record WikiArcDto(int Id, string Name, string Slug, int Order, int GlobalOrder, int SagaId, string SagaName, string SagaSlug, int SagaOrder);
