using System.Buffers;

namespace OnePieceMap.Application.Common;

// Slugs come from the URL and go into cache keys and queries. One that couldn't exist is refused before either.
public static class SlugGuard
{
    public const int MaxLength = 128;

    private static readonly SearchValues<char> Allowed = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");

    public static bool IsValid(string? slug) =>
        !string.IsNullOrEmpty(slug) && slug.Length <= MaxLength && !slug.AsSpan().ContainsAnyExcept(Allowed);
}
