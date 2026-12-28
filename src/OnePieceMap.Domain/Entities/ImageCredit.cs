namespace OnePieceMap.Domain.Entities;

// Who holds the rights to an image and where it came from. Holder is shown as written
// ("© Name / Publisher"), never translated; License is free text ("CC BY-SA 4.0",
// "Used with permission").
public record ImageCredit(string Holder, string? SourceUrl = null, string? License = null);
