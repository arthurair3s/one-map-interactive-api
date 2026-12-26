namespace OnePieceMap.Domain.Entities;

public class Saga
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;   // unique, en (idioma padrão)
    public string Slug { get; set; } = null!;   // unique, estável e neutro de idioma — identifica a saga na URL pública
    public int Order { get; set; }              // unique
    public Dictionary<string, SagaTranslation>? Translations { get; set; }
    public ICollection<Arc> Arcs { get; set; } = new List<Arc>();
}
