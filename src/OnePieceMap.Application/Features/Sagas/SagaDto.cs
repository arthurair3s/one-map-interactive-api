using OnePieceMap.Domain.Entities;

namespace OnePieceMap.Application.Features.Sagas;

public record SagaDto(int Id, string Name, string Slug, int Order);

public record CreateSagaDto(string Name, string Slug, int Order, Dictionary<string, SagaTranslation>? Translations = null);

public record UpdateSagaDto(string Name, string Slug, int Order, Dictionary<string, SagaTranslation>? Translations = null);
