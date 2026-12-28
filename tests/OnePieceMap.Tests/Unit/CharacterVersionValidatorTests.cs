using OnePieceMap.Application.Features.CharacterVersions;
using OnePieceMap.Domain.Entities;

namespace OnePieceMap.Tests.Unit;

// RN13: an image must carry its credit; "" is a valid "no image".
public class CharacterVersionValidatorTests
{
    private static bool IsValid(string imageUrl, ImageCredit? credit)
    {
        var create = new CreateCharacterVersionDto(1, "Zoro", "", null, "Alive", 1, imageUrl, "...", null, credit);
        var update = new UpdateCharacterVersionDto(1, "Zoro", "", null, "Alive", 1, imageUrl, "...", null, credit);

        var created = new CreateCharacterVersionDtoValidator().Validate(create).IsValid;
        Assert.Equal(created, new UpdateCharacterVersionDtoValidator().Validate(update).IsValid);
        return created;
    }

    [Fact]
    public void WithoutImage_NeedsNoCredit() => Assert.True(IsValid("", null));

    [Fact]
    public void WithImage_NeedsCredit()
    {
        Assert.False(IsValid("/zoro.webp", null));
        Assert.False(IsValid("/zoro.webp", new ImageCredit("")));
        Assert.True(IsValid("/zoro.webp", new ImageCredit("© Someone")));
    }

    [Theory]
    [InlineData("https://example.com/zoro", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("/zoro", false)]
    [InlineData("", false)]
    public void SourceUrl_MustBeAbsoluteHttp(string sourceUrl, bool expected) =>
        Assert.Equal(expected, IsValid("/zoro.webp", new ImageCredit("© Someone", sourceUrl)));
}
