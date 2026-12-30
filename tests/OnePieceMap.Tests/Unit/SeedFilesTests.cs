using System.Text.Json;
using System.Text.Json.Nodes;
using OnePieceMap.Application.Common;
using OnePieceMap.Application.Features.CharacterVersions;
using OnePieceMap.Domain.Entities;

namespace OnePieceMap.Tests.Unit;

// The seed goes straight to the database, past the validators of the write endpoints.
public class SeedFilesTests
{
    private static readonly string SeedDirectory = Path.Combine(AppContext.BaseDirectory, "OnePieceMap.Infrastructure", "Seed");

    // No image has a credit yet: this waits for the first one.
    [Fact]
    public void EveryImageCredit_IsValid_AndLinksOnlyToHttp()
    {
        var validator = new ImageCreditValidator();

        Assert.All(ValuesOf("imageCredit"), found =>
        {
            var credit = found.Value.Deserialize<ImageCredit>(JsonSerializerOptions.Web)!;
            Assert.True(validator.Validate(credit).IsValid, $"{found.File}: {found.Value.ToJsonString()}");
        });
    }

    // Any other would be a page that always answers 404.
    [Fact]
    public void EverySlug_PassesTheGuard()
    {
        var slugs = ValuesOf("slug").ToList();

        Assert.NotEmpty(slugs);
        Assert.All(slugs, found => Assert.True(SlugGuard.IsValid(found.Value.GetValue<string>()), $"{found.File}: {found.Value}"));
    }

    // Any other would never be shown.
    [Fact]
    public void EveryTranslation_IsInASupportedLocale()
    {
        var locales = ValuesOf("translations").SelectMany(found => found.Value.AsObject().Select(t => t.Key)).Distinct().ToList();

        Assert.NotEmpty(locales);
        Assert.All(locales, locale => Assert.Contains(locale, LocaleResolver.SupportedLocales));
    }

    private static IEnumerable<(string File, JsonNode Value)> ValuesOf(string property) =>
        Directory.GetFiles(SeedDirectory, "*.json", SearchOption.AllDirectories)
            .SelectMany(file => Find(JsonNode.Parse(File.ReadAllText(file)), property).Select(value => (Path.GetFileName(file), value)));

    // Without minding the case, like the seed reads them.
    private static IEnumerable<JsonNode> Find(JsonNode? node, string property) => node switch
    {
        JsonObject o => o.SelectMany(p => p.Value is { } value && p.Key.Equals(property, StringComparison.OrdinalIgnoreCase)
            ? Find(value, property).Prepend(value)
            : Find(p.Value, property)),
        JsonArray a => a.SelectMany(item => Find(item, property)),
        _ => [],
    };
}
