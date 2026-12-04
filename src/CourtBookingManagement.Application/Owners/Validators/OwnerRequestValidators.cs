using CourtBookingManagement.Application.Auth;
using CourtBookingManagement.Application.Owners.Models;
using FluentValidation;

namespace CourtBookingManagement.Application.Owners.Validators;

public sealed class CreateOwnerRequestValidator : AbstractValidator<CreateOwnerRequest>
{
    public CreateOwnerRequestValidator()
    {
        When(x => x.UserId == Guid.Empty, () =>
        {
            RuleFor(x => x.FullName).NotEmpty().MaximumLength(100).Must(AccountInput.IsName);
            RuleFor(x => x.Email).NotEmpty().Must(AccountInput.IsEmail).MaximumLength(255);
            RuleFor(x => x.PhoneNumber).NotEmpty().MaximumLength(20)
                .Matches(@"^\+?[0-9]{8,15}$");
            RuleFor(x => x.InitialPassword).NotEmpty().MinimumLength(8)
                .Must(password => password is null || System.Text.Encoding.UTF8.GetByteCount(password) <= 72)
                .WithMessage("Initial password must be at most 72 bytes.");
        });
        RuleFor(x => x.BusinessName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.TaxId).MaximumLength(50).Must(AccountInput.IsTaxId);
    }
}

public sealed class UpdateOwnerRequestValidator : AbstractValidator<UpdateOwnerRequest>
{
    public UpdateOwnerRequestValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100).Must(AccountInput.IsName).When(x => x.FullName is not null);
        RuleFor(x => x.Email).NotEmpty().Must(AccountInput.IsEmail).MaximumLength(255).When(x => x.Email is not null);
        RuleFor(x => x.PhoneNumber).MaximumLength(20).Matches(@"^\+?[0-9]{8,15}$")
            .When(x => !string.IsNullOrEmpty(x.PhoneNumber));
        RuleFor(x => x.InitialPassword).MinimumLength(8)
            .Must(password => password is null || System.Text.Encoding.UTF8.GetByteCount(password) <= 72)
            .WithMessage("New password must be at most 72 bytes.")
            .When(x => !string.IsNullOrEmpty(x.InitialPassword));
        RuleFor(x => x.BusinessName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.TaxId).MaximumLength(50).Must(AccountInput.IsTaxId);
    }
}
