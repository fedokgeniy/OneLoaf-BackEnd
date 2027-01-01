using OneLoaf.Domain;

namespace OneLoaf.CoreApi.Application.Auth;

/// <summary>Body of <c>POST /auth/confirm-email</c>.</summary>
/// <param name="Token">Value from the link in the confirmation letter.</param>
public sealed record ConfirmEmailRequest(string Token);

/// <summary>Body of <c>POST /auth/resend-confirmation</c> and <c>POST /auth/forgot-password</c>.</summary>
/// <param name="Email">Login e-mail of the account.</param>
public sealed record EmailRequest(string Email);

/// <summary>Body of <c>POST /auth/reset-password</c>.</summary>
/// <param name="Token">Value from the link in the letter.</param>
/// <param name="Password">New password, 8-128 characters.</param>
public sealed record ResetPasswordRequest(string Token, string Password);

/// <summary>Body of <c>POST /auth/change-password</c>.</summary>
/// <param name="CurrentPassword">Password the user signs in with now.</param>
/// <param name="NewPassword">New password, 8-128 characters.</param>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>Whether a new account has to confirm its e-mail address.</summary>
/// <param name="ConfirmEmail">True when letters can be sent (an SMTP server is configured); otherwise a new account
/// counts as confirmed at once.</param>
public sealed record AccountEmailOptions(bool ConfirmEmail);

/// <summary>How long the one-time links sent by e-mail stay valid.</summary>
public static class AccountLinkLifetimes
{
    /// <summary>Link that confirms the e-mail address of a new account.</summary>
    public static readonly TimeSpan ConfirmEmail = TimeSpan.FromHours(24);

    /// <summary>Link that sets a new password.</summary>
    public static readonly TimeSpan ResetPassword = TimeSpan.FromHours(1);
}

/// <summary>The password was right, but the e-mail address of the account is not confirmed yet.</summary>
public sealed class EmailNotConfirmedException : Exception
{
    /// <summary>Client-safe message.</summary>
    public const string DefaultMessage = "Confirm your e-mail address to sign in: open the link from the letter we sent.";

    /// <summary>Creates the exception with the default message.</summary>
    public EmailNotConfirmedException()
        : base(DefaultMessage)
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public EmailNotConfirmedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    public EmailNotConfirmedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Data access for <c>account_tokens</c>: only hashes of the link values are stored.</summary>
public interface IAccountTokenStore
{
    /// <summary>Stores the hash of a new link and makes the earlier unused links of the same purpose worthless.</summary>
    Task ReplaceAsync(Guid userId, AccountTokenPurpose purpose, string tokenHash, DateTimeOffset expiresAt, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>
    /// Uses the link once: returns its user when the hash is known, of this purpose, not used and not expired;
    /// otherwise null. Two requests with the same link cannot both succeed.
    /// </summary>
    Task<Guid?> ConsumeAsync(string tokenHash, AccountTokenPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken);
}
