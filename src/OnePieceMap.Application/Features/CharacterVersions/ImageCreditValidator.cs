using FluentValidation;
using OnePieceMap.Domain.Entities;

namespace OnePieceMap.Application.Features.CharacterVersions;

public class ImageCreditValidator : AbstractValidator<ImageCredit>
{
    public ImageCreditValidator()
    {
        RuleFor(x => x.Holder).NotEmpty().MaximumLength(200);
        RuleFor(x => x.License).MaximumLength(200);
        // The site renders this as a link, so only http(s) may get in.
        RuleFor(x => x.SourceUrl)
            .Must(url => Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            .WithMessage("SourceUrl must be an absolute http(s) URL.")
            .When(x => x.SourceUrl is not null);
    }
}
