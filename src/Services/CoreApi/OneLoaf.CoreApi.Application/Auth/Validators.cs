using FluentValidation;
using OneLoaf.CoreApi.Application.Account;
using OneLoaf.CoreApi.Application.Common;

namespace OneLoaf.CoreApi.Application.Auth;

/// <summary>Validates <see cref="RegisterRequest"/> with the same limits as the database.</summary>
public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    /// <summary>Creates the rules.</summary>
    public RegisterRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .MaximumLength(ValidationLimits.EmailMaxLength)
            .Matches(ValidationLimits.EmailPattern).WithMessage("'Email' is not a valid e-mail address.")
            .Must(e => e is null || !e.Trim().EndsWith(ValidationLimits.DeletedAccountDomain, StringComparison.OrdinalIgnoreCase))
            .WithMessage("'Email' is not a valid e-mail address.");
        RuleFor(x => x.Password)
            .NotEmpty()
            .Length(ValidationLimits.PasswordMinLength, ValidationLimits.PasswordMaxLength);
        RuleFor(x => x.DisplayName)
            .NotEmpty()
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage("'Display Name' must not be blank.")
            .MaximumLength(ValidationLimits.DisplayNameMaxLength);
    }
}

/// <summary>Validates <see cref="LoginRequest"/>. No password policy here: a wrong password is a 401, not a 400.</summary>
public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    /// <summary>Creates the rules.</summary>
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(ValidationLimits.EmailMaxLength);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(ValidationLimits.PasswordMaxLength);
    }
}

/// <summary>Validates <see cref="ConfirmEmailRequest"/>.</summary>
public sealed class ConfirmEmailRequestValidator : AbstractValidator<ConfirmEmailRequest>
{
    /// <summary>Creates the rules.</summary>
    public ConfirmEmailRequestValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(ValidationLimits.LinkTokenMaxLength);
    }
}

/// <summary>Validates <see cref="EmailRequest"/>. No format rule: an unknown address gets the same answer.</summary>
public sealed class EmailRequestValidator : AbstractValidator<EmailRequest>
{
    /// <summary>Creates the rules.</summary>
    public EmailRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(ValidationLimits.EmailMaxLength);
    }
}

/// <summary>Validates <see cref="ResetPasswordRequest"/> with the password rule of the registration.</summary>
public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    /// <summary>Creates the rules.</summary>
    public ResetPasswordRequestValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(ValidationLimits.LinkTokenMaxLength);
        RuleFor(x => x.Password).NotEmpty().Length(ValidationLimits.PasswordMinLength, ValidationLimits.PasswordMaxLength);
    }
}

/// <summary>Validates <see cref="ChangePasswordRequest"/> with the password rule of the registration.</summary>
public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    /// <summary>Creates the rules.</summary>
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(ValidationLimits.PasswordMaxLength);
        RuleFor(x => x.NewPassword).NotEmpty().Length(ValidationLimits.PasswordMinLength, ValidationLimits.PasswordMaxLength);
    }
}

/// <summary>Validates <see cref="DeleteAccountRequest"/>.</summary>
public sealed class DeleteAccountRequestValidator : AbstractValidator<DeleteAccountRequest>
{
    /// <summary>Creates the rules.</summary>
    public DeleteAccountRequestValidator()
    {
        RuleFor(x => x.Password).NotEmpty().MaximumLength(ValidationLimits.PasswordMaxLength);
    }
}
