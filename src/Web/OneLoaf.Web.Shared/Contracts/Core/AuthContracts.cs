namespace OneLoaf.Web.Shared.Contracts.Core;

/// <summary><c>POST /api/v1/auth/register</c> body.</summary>
public sealed record RegisterRequest(string Email, string Password, string DisplayName);

/// <summary><c>POST /api/v1/auth/register</c> 201 response.</summary>
public sealed record RegisterResponse(Guid UserId, bool EmailConfirmed);

/// <summary><c>POST /api/v1/auth/login</c> body.</summary>
public sealed record LoginRequest(string Email, string Password);

/// <summary><c>POST /api/v1/auth/login</c> and <c>auth/refresh</c> 200 response: a 60-minute access token (the refresh token is an HttpOnly cookie).</summary>
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);

/// <summary>The signed-in user (<c>GET /api/v1/me</c>, also part of <see cref="LoginResponse"/>).</summary>
public sealed record UserDto(
    Guid Id,
    string Email,
    string DisplayName,
    string Role,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt);

/// <summary><c>POST /api/v1/auth/confirm-email</c> body: the value from the link of the confirmation letter.</summary>
public sealed record ConfirmEmailRequest(string Token);

/// <summary><c>POST /api/v1/auth/resend-confirmation</c> and <c>auth/forgot-password</c> body.</summary>
public sealed record EmailRequest(string Email);

/// <summary><c>POST /api/v1/auth/reset-password</c> body: the value from the link and the new password.</summary>
public sealed record ResetPasswordRequest(string Token, string Password);

/// <summary><c>POST /api/v1/auth/change-password</c> body.</summary>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary><c>DELETE /me</c> body (US-04): the password confirms the deletion.</summary>
public sealed record DeleteAccountRequest(string Password);
