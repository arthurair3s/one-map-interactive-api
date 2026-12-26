using FluentValidation;

namespace OnePieceMap.Application.Features.Sagas;

public class CreateSagaDtoValidator : AbstractValidator<CreateSagaDto>
{
    public CreateSagaDtoValidator()
    {
        RuleFor(x => x.Name).NotEmpty();
        RuleFor(x => x.Slug).NotEmpty()
            .Matches("^[a-z0-9]+(-[a-z0-9]+)*$")
            .WithMessage("Slug must be lowercase words separated by single hyphens.");
        RuleFor(x => x.Order).GreaterThan(0);
    }
}

public class UpdateSagaDtoValidator : AbstractValidator<UpdateSagaDto>
{
    public UpdateSagaDtoValidator()
    {
        RuleFor(x => x.Name).NotEmpty();
        RuleFor(x => x.Slug).NotEmpty()
            .Matches("^[a-z0-9]+(-[a-z0-9]+)*$")
            .WithMessage("Slug must be lowercase words separated by single hyphens.");
        RuleFor(x => x.Order).GreaterThan(0);
    }
}
