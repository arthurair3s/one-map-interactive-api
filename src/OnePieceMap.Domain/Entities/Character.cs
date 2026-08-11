namespace OnePieceMap.Domain.Entities;

public class Character
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;
    public string Slug { get; set; } = null!;    // unique
    // Most names don't change between languages (One Piece names are usually kept as-is
    // in translation) — this exists for the exceptions, not as a rule every character needs.
    public Dictionary<string, CharacterTranslation>? Translations { get; set; }
    public ICollection<CharacterVersion> Versions { get; set; } = new List<CharacterVersion>();
}
