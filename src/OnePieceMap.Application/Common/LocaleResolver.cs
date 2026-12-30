namespace OnePieceMap.Application.Common;

// RN12: locale resolution with fallback, resolved in C# (not SQL) — same pattern as RN05.
public static class LocaleResolver
{
    public const string DefaultLocale = "en";

    // The languages the content is written in. A new one in Seed/ has to be added here too.
    public static readonly IReadOnlyList<string> SupportedLocales = [DefaultLocale, "pt"];

    // Always one of SupportedLocales, so it's safe to use in a cache key.
    public static string Normalize(string? locale)
    {
        var requested = locale.AsSpan().Trim();
        foreach (var supported in SupportedLocales)
        {
            if (requested.Equals(supported, StringComparison.OrdinalIgnoreCase))
            {
                return supported;
            }
        }

        return DefaultLocale;
    }

    public static string Resolve<TTranslation>(
        string defaultValue,
        Dictionary<string, TTranslation>? translations,
        string? locale,
        Func<TTranslation, string> select)
        => !string.IsNullOrEmpty(locale)
            && locale != DefaultLocale
            && translations is not null
            && translations.TryGetValue(locale, out var translation)
                ? select(translation)
                : defaultValue;
}
