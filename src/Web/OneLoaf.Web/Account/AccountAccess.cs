using OneLoaf.Web.Shared.Api;

namespace OneLoaf.Web.Account;

/// <summary>What the account pages do apart from signing in: confirm the e-mail address and manage the password.</summary>
public interface IAccountAccess
{
    /// <summary>Confirms the e-mail address with the value from the link of the letter.</summary>
    Task<ApiResult> ConfirmEmailAsync(string token, CancellationToken ct = default);

    /// <summary>Asks for the confirmation letter again; the answer is the same for an unknown address.</summary>
    Task<ApiResult> ResendConfirmationAsync(string email, CancellationToken ct = default);

    /// <summary>Asks for a letter with a link that sets a new password; the answer is the same for an unknown address.</summary>
    Task<ApiResult> RequestPasswordResetAsync(string email, CancellationToken ct = default);

    /// <summary>Sets a new password with the value from the link of the letter.</summary>
    Task<ApiResult> ResetPasswordAsync(string token, string password, CancellationToken ct = default);

    /// <summary>Changes the password of the signed-in user; this browser stays signed in.</summary>
    Task<ApiResult> ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct = default);
}

/// <summary><see cref="IAccountAccess"/> over the Core API.</summary>
public sealed class AccountAccess(AccountApi account) : IAccountAccess
{
    /// <inheritdoc />
    public Task<ApiResult> ConfirmEmailAsync(string token, CancellationToken ct = default) =>
        account.ConfirmEmailAsync(token, ct);

    /// <inheritdoc />
    public Task<ApiResult> ResendConfirmationAsync(string email, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        return account.ResendConfirmationAsync(email.Trim(), ct);
    }

    /// <inheritdoc />
    public Task<ApiResult> RequestPasswordResetAsync(string email, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        return account.ForgotPasswordAsync(email.Trim(), ct);
    }

    /// <inheritdoc />
    public Task<ApiResult> ResetPasswordAsync(string token, string password, CancellationToken ct = default) =>
        account.ResetPasswordAsync(token, password, ct);

    /// <inheritdoc />
    public Task<ApiResult> ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct = default) =>
        account.ChangePasswordAsync(currentPassword, newPassword, ct);
}
