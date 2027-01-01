using Microsoft.Extensions.Logging;
using OneLoaf.CoreApi.Application.Account;
using OneLoaf.Domain;
using OneLoaf.Domain.Entities;
using OneLoaf.Messaging;
using OneLoaf.Messaging.Contracts;
using OneLoaf.SharedKernel.Exceptions;

namespace OneLoaf.CoreApi.Application.Auth;

/// <summary>
/// Registration (US-01), login (US-02), confirmation of the e-mail address and passwords: reset by a link and change
/// by the signed-in user.
/// </summary>
public sealed partial class AuthService(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IAccessTokenIssuer tokenIssuer,
    IRefreshTokenStore refreshTokens,
    IAccountTokenStore accountTokens,
    IEventPublisher events,
    SessionOptions session,
    AccountEmailOptions emailOptions,
    TimeProvider timeProvider,
    ILogger<AuthService> logger)
{
    /// <summary>Message for a duplicate e-mail (409).</summary>
    public const string EmailTakenMessage = "An account with this e-mail already exists.";

    /// <summary>Message for a blocked account (403).</summary>
    public const string BlockedMessage = "This account is blocked. Write to the administrator of the service.";

    /// <summary>Message for a link that is unknown, used or expired (422).</summary>
    public const string InvalidLinkMessage = "The link is invalid or has expired. Ask for a new one.";

    /// <summary>Message when the current password is wrong (403).</summary>
    public const string WrongPasswordMessage = "The current password is incorrect.";

    private const string DummyPassword = "timing-equalization-only";
    private static string? _dummyHash;

    /// <summary>
    /// Creates the account and its empty workspace (<c>users</c> + <c>kitchen_settings</c> in one transaction) and
    /// sends the letter with the confirmation link; the account cannot sign in until the link is opened.
    /// A concurrent duplicate is still rejected by the unique index (23505 → 409).
    /// </summary>
    /// <exception cref="ConflictException">The e-mail is already registered.</exception>
    public async Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var email = EmailNormalizer.Clean(request.Email);
        var normalizedEmail = EmailNormalizer.Normalize(request.Email);
        if (await users.EmailExistsAsync(normalizedEmail, cancellationToken))
        {
            throw new ConflictException(EmailTakenMessage);
        }

        var user = new User
        {
            Email = email,
            NormalizedEmail = normalizedEmail,
            PasswordHash = passwordHasher.Hash(request.Password),
            DisplayName = request.DisplayName.Trim(),
            Role = UserRole.User,
            EmailConfirmedAt = emailOptions.ConfirmEmail ? null : timeProvider.GetUtcNow().UtcDateTime,
            KitchenSettings = new KitchenSettings
            {
                PackagingCostPerLoaf = KitchenSettingsDefaults.PackagingCostPerLoaf,
                LossRatePercent = KitchenSettingsDefaults.LossRatePercent,
                Currency = KitchenSettingsDefaults.Currency,
                TimeZone = KitchenSettingsDefaults.TimeZone,
            },
        };

        var userId = await users.AddAsync(user, cancellationToken);
        LogRegistered(logger, userId);
        if (emailOptions.ConfirmEmail)
        {
            await SendConfirmationAsync(userId, cancellationToken);
        }

        return new RegisterResponse(userId, !emailOptions.ConfirmEmail);
    }

    /// <summary>
    /// Checks the credentials and issues an access token and the first refresh token of a new family. Returns null for
    /// an unknown e-mail and for a wrong password alike, and spends the same hashing time in both cases, so the
    /// response does not reveal which accounts exist.
    /// </summary>
    /// <exception cref="ForbiddenException">The password is right, but an administrator blocked the account.</exception>
    /// <exception cref="EmailNotConfirmedException">The password is right, but the e-mail address is not confirmed.</exception>
    public async Task<SessionTokens?> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var credentials = await users.FindByEmailAsync(EmailNormalizer.Normalize(request.Email), cancellationToken);
        if (credentials is null)
        {
            var dummyHash = LazyInitializer.EnsureInitialized(ref _dummyHash, () => passwordHasher.Hash(DummyPassword));
            passwordHasher.Verify(dummyHash, request.Password);
            LogLoginFailed(logger);
            return null;
        }

        var check = passwordHasher.Verify(credentials.PasswordHash, request.Password);
        if (check == PasswordCheck.Failed)
        {
            LogLoginFailed(logger);
            return null;
        }

        if (credentials.BlockedAt is not null)
        {
            LogLoginBlocked(logger, credentials.Id);
            throw new ForbiddenException(BlockedMessage);
        }

        if (credentials.EmailConfirmedAt is null)
        {
            throw new EmailNotConfirmedException();
        }

        var now = timeProvider.GetUtcNow();
        var newHash = check == PasswordCheck.SuccessRehashNeeded ? passwordHasher.Hash(request.Password) : null;
        await users.RecordLoginAsync(credentials.Id, now, newHash, cancellationToken);

        LogLoggedIn(logger, credentials.Id);
        return await IssueAsync(credentials, Guid.NewGuid(), now, credentials.ToProfile() with { LastLoginAt = now }, cancellationToken);
    }

    /// <summary>
    /// Exchanges a refresh token for a new access token and the next refresh token of the same family (rotation).
    /// Returns null for an unknown, expired or revoked token. A token that was already exchanged is a sign that it was
    /// copied: its whole family is revoked, so neither the thief nor the owner can continue without the password.
    /// </summary>
    public async Task<SessionTokens?> RefreshAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var stored = await refreshTokens.FindAsync(RefreshTokenValues.Hash(refreshToken), cancellationToken);
        if (stored is null || stored.RevokedAt is not null || stored.ExpiresAt <= now)
        {
            return null;
        }

        if (stored.RotatedAt is { } rotatedAt && now - rotatedAt > session.RotationGrace)
        {
            await refreshTokens.RevokeFamilyAsync(stored.FamilyId, now, cancellationToken);
            LogReuse(logger, stored.UserId);
            return null;
        }

        if (stored.RotatedAt is null)
        {
            // False when a parallel request exchanged the token a moment ago: the same case as the grace period above
            // (two tabs of one browser, a repeated request), so the sign-in continues.
            await refreshTokens.MarkRotatedAsync(stored.Id, now, cancellationToken);
        }

        var credentials = await users.FindByIdAsync(stored.UserId, cancellationToken);
        return credentials is null || credentials.BlockedAt is not null
            ? null
            : await IssueAsync(credentials, stored.FamilyId, now, credentials.ToProfile(), cancellationToken);
    }

    /// <summary>Signs out: revokes the family of the refresh token, so the browser cannot get new access tokens.</summary>
    public async Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        if (await refreshTokens.FindAsync(RefreshTokenValues.Hash(refreshToken), cancellationToken) is { } stored)
        {
            await refreshTokens.RevokeFamilyAsync(stored.FamilyId, timeProvider.GetUtcNow(), cancellationToken);
        }
    }

    /// <summary>Confirms the e-mail address with the link from the letter; the account can sign in afterwards.</summary>
    /// <exception cref="BusinessRuleException">The link is unknown, used or expired.</exception>
    public async Task ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = timeProvider.GetUtcNow();
        var userId = await accountTokens.ConsumeAsync(
                RefreshTokenValues.Hash(request.Token), AccountTokenPurpose.ConfirmEmail, now, cancellationToken)
            ?? throw new BusinessRuleException(InvalidLinkMessage);
        await users.ConfirmEmailAsync(userId, now, cancellationToken);
        LogEmailConfirmed(logger, userId);
    }

    /// <summary>
    /// Sends the confirmation letter again. Nothing happens for an unknown e-mail or a confirmed account, and the
    /// caller cannot tell the difference.
    /// </summary>
    public async Task ResendConfirmationAsync(EmailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var credentials = await users.FindByEmailAsync(EmailNormalizer.Normalize(request.Email), cancellationToken);
        if (credentials is { EmailConfirmedAt: null })
        {
            await SendConfirmationAsync(credentials.Id, cancellationToken);
        }
    }

    /// <summary>
    /// Sends a letter with a link that sets a new password. Nothing happens for an unknown e-mail, and the caller
    /// cannot tell the difference.
    /// </summary>
    public async Task RequestPasswordResetAsync(EmailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var credentials = await users.FindByEmailAsync(EmailNormalizer.Normalize(request.Email), cancellationToken);
        if (credentials is null)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        var (token, expiresAt) = await CreateLinkAsync(
            credentials.Id, AccountTokenPurpose.ResetPassword, AccountLinkLifetimes.ResetPassword, now, cancellationToken);
        await events.PublishAsync(new PasswordResetRequested(credentials.Id, token, expiresAt, now), cancellationToken);
        LogResetRequested(logger, credentials.Id);
    }

    /// <summary>
    /// Sets a new password with the link from the letter and signs the account out everywhere. The link came to the
    /// mailbox of the account, so it also confirms the e-mail address.
    /// </summary>
    /// <exception cref="BusinessRuleException">The link is unknown, used or expired.</exception>
    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = timeProvider.GetUtcNow();
        var userId = await accountTokens.ConsumeAsync(
                RefreshTokenValues.Hash(request.Token), AccountTokenPurpose.ResetPassword, now, cancellationToken)
            ?? throw new BusinessRuleException(InvalidLinkMessage);
        await users.SetPasswordAsync(userId, passwordHasher.Hash(request.Password), cancellationToken);
        await users.ConfirmEmailAsync(userId, now, cancellationToken);
        await refreshTokens.RevokeUserAsync(userId, exceptFamilyId: null, now, cancellationToken);
        LogPasswordReset(logger, userId);
    }

    /// <summary>
    /// Changes the password of the signed-in user after re-checking the current one. The other sign-ins of the account
    /// end; the browser that made the change (the family of <paramref name="refreshToken"/>) stays signed in.
    /// </summary>
    /// <exception cref="NotFoundException">The account no longer exists.</exception>
    /// <exception cref="ForbiddenException">The current password is wrong.</exception>
    public async Task ChangePasswordAsync(
        Guid userId, ChangePasswordRequest request, string? refreshToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var credentials = await users.FindByIdAsync(userId, cancellationToken)
            ?? throw new NotFoundException(AccountService.AccountNotFoundMessage);
        if (passwordHasher.Verify(credentials.PasswordHash, request.CurrentPassword) == PasswordCheck.Failed)
        {
            throw new ForbiddenException(WrongPasswordMessage);
        }

        await users.SetPasswordAsync(userId, passwordHasher.Hash(request.NewPassword), cancellationToken);

        var current = string.IsNullOrWhiteSpace(refreshToken)
            ? null
            : await refreshTokens.FindAsync(RefreshTokenValues.Hash(refreshToken), cancellationToken);
        await refreshTokens.RevokeUserAsync(
            userId, current?.UserId == userId ? current.FamilyId : null, timeProvider.GetUtcNow(), cancellationToken);
        LogPasswordChanged(logger, userId);
    }

    private async Task SendConfirmationAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var (token, expiresAt) = await CreateLinkAsync(
            userId, AccountTokenPurpose.ConfirmEmail, AccountLinkLifetimes.ConfirmEmail, now, cancellationToken);
        await events.PublishAsync(new EmailConfirmationRequested(userId, token, expiresAt, now), cancellationToken);
    }

    private async Task<(string Token, DateTimeOffset ExpiresAt)> CreateLinkAsync(
        Guid userId, AccountTokenPurpose purpose, TimeSpan lifetime, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var token = RefreshTokenValues.Create();
        var expiresAt = now.Add(lifetime);
        await accountTokens.ReplaceAsync(userId, purpose, RefreshTokenValues.Hash(token), expiresAt, now, cancellationToken);
        return (token, expiresAt);
    }

    private async Task<SessionTokens> IssueAsync(
        UserCredentials credentials, Guid familyId, DateTimeOffset now, UserProfileDto profile, CancellationToken cancellationToken)
    {
        var access = tokenIssuer.Issue(new TokenSubject(credentials.Id, credentials.Email, credentials.DisplayName, credentials.Role));
        var refresh = new IssuedRefreshToken(RefreshTokenValues.Create(), now.Add(session.RefreshTokenLifetime));
        await refreshTokens.AddAsync(credentials.Id, familyId, RefreshTokenValues.Hash(refresh.Value), refresh.ExpiresAt, cancellationToken);
        return new SessionTokens(new LoginResponse(access.Token, access.ExpiresAt, profile), refresh);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} registered")]
    private static partial void LogRegistered(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} confirmed the e-mail address")]
    private static partial void LogEmailConfirmed(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Password reset link requested for user {UserId}")]
    private static partial void LogResetRequested(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} set a new password by a link")]
    private static partial void LogPasswordReset(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} changed the password")]
    private static partial void LogPasswordChanged(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} logged in")]
    private static partial void LogLoggedIn(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh token reuse for user {UserId}: the session was revoked")]
    private static partial void LogReuse(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Login refused: user {UserId} is blocked")]
    private static partial void LogLoginBlocked(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Login failed: invalid credentials")]
    private static partial void LogLoginFailed(ILogger logger);
}
