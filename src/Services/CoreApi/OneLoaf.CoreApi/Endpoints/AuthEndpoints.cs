using Microsoft.AspNetCore.Http.HttpResults;
using OneLoaf.CoreApi.Application.Auth;
using OneLoaf.CoreApi.RateLimiting;
using OneLoaf.ServiceDefaults.Constants;
using OneLoaf.ServiceDefaults.Errors;
using OneLoaf.ServiceDefaults.Validation;
using OneLoaf.SharedKernel.Security;
using SessionOptions = OneLoaf.CoreApi.Application.Auth.SessionOptions;

namespace OneLoaf.CoreApi.Endpoints;

/// <summary>
/// Registration, login, session refresh and logout (US-01, US-02), confirmation of the e-mail address and passwords.
/// Rate limited per client IP.
/// </summary>
public static class AuthEndpoints
{
    /// <summary>Route of the group.</summary>
    public const string GroupRoute = Routes.ApiV1 + "/auth";

    /// <summary>Generic message for a failed login: the same for an unknown e-mail and a wrong password (US-02).</summary>
    public const string InvalidCredentialsTitle = "Invalid e-mail or password.";

    /// <summary>Title of the 403 for a right password of an account whose e-mail address is not confirmed.</summary>
    public const string EmailNotConfirmedTitle = "The e-mail address is not confirmed.";

    /// <summary>Name of the refresh token cookie.</summary>
    public const string RefreshCookieName = "oneloaf_refresh";

    /// <summary>Message when the refresh token cannot be exchanged.</summary>
    public const string SessionEndedTitle = "The session has ended. Sign in again.";

    /// <summary>Maps the endpoints.</summary>
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(GroupRoute)
            .WithTags(ApiTags.Auth)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/register", RegisterAsync)
            .AllowAnonymous()
            .WithValidation<RegisterRequest>()
            .WithName("Register")
            .WithSummary("Register a new account")
            .WithDescription("US-01. Creates the user and an empty workspace (kitchen settings with defaults) and sends " +
                             "a letter with a link that confirms the e-mail address; the account can sign in after that.")
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/login", LoginAsync)
            .AllowAnonymous()
            .WithValidation<LoginRequest>()
            .WithName("Login")
            .WithSummary("Log in and get an access token")
            .WithDescription("US-02. Returns an RS256 JWT and sets the refresh token as an HttpOnly cookie. Unknown e-mail " +
                             "and wrong password give the same 401. A right password of an account whose e-mail address " +
                             "is not confirmed gives 403 with the type email-not-confirmed; 403 also when an administrator blocked the account.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/confirm-email", ConfirmEmailAsync)
            .AllowAnonymous()
            .WithValidation<ConfirmEmailRequest>()
            .WithName("ConfirmEmail")
            .WithSummary("Confirm the e-mail address")
            .WithDescription("US-01. Takes the value from the link of the confirmation letter. The link works once and for 24 hours.")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/resend-confirmation", ResendConfirmationAsync)
            .AllowAnonymous()
            .WithValidation<EmailRequest>()
            .WithName("ResendConfirmation")
            .WithSummary("Send the confirmation letter again")
            .WithDescription("US-01. Always 202: an unknown e-mail and a confirmed account get the same answer. The earlier link stops working.");

        group.MapPost("/forgot-password", ForgotPasswordAsync)
            .AllowAnonymous()
            .WithValidation<EmailRequest>()
            .WithName("ForgotPassword")
            .WithSummary("Send a letter with a link to set a new password")
            .WithDescription("US-02. Always 202: an unknown e-mail gets the same answer. The link works once and for one hour.");

        group.MapPost("/reset-password", ResetPasswordAsync)
            .AllowAnonymous()
            .WithValidation<ResetPasswordRequest>()
            .WithName("ResetPassword")
            .WithSummary("Set a new password with the link from the letter")
            .WithDescription("US-02. Signs the account out everywhere; the link also confirms the e-mail address.")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/change-password", ChangePasswordAsync)
            .RequireAuthorization()
            .WithValidation<ChangePasswordRequest>()
            .WithName("ChangePassword")
            .WithSummary("Change the password of the signed-in user")
            .WithDescription("US-02. Requires the current password. The other sign-ins of the account end; this browser stays signed in.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/refresh", RefreshAsync)
            .AllowAnonymous()
            .WithName("RefreshSession")
            .WithSummary("Exchange the refresh token cookie for a new access token")
            .WithDescription("US-02. The cookie is replaced by the next token of the same sign-in (rotation). 401 for a " +
                             "missing, expired or revoked token; a token that was already exchanged revokes the whole sign-in.")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/logout", LogoutAsync)
            .AllowAnonymous()
            .WithName("Logout")
            .WithSummary("Log out")
            .WithDescription("US-02. Revokes the refresh tokens of this sign-in and removes the cookie; the access token " +
                             "expires by itself and the client discards it.");

        return app;
    }

    private static async Task<Created<RegisterResponse>> RegisterAsync(
        RegisterRequest request, AuthService auth, CancellationToken cancellationToken)
    {
        var response = await auth.RegisterAsync(request, cancellationToken);
        return TypedResults.Created(MeEndpoints.GroupRoute, response);
    }

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> LoginAsync(
        LoginRequest request, AuthService auth, HttpContext http, SessionOptions options,
        CancellationToken cancellationToken)
    {
        SessionTokens? tokens;
        try
        {
            tokens = await auth.LoginAsync(request, cancellationToken);
        }
        catch (EmailNotConfirmedException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: EmailNotConfirmedTitle,
                detail: ex.Message, type: ProblemTypes.EmailNotConfirmed);
        }

        if (tokens is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: InvalidCredentialsTitle,
                type: ProblemTypes.Unauthorized);
        }

        SetRefreshCookie(http, options, tokens.RefreshToken);
        return TypedResults.Ok(tokens.Response);
    }

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> RefreshAsync(
        AuthService auth, HttpContext http, SessionOptions options, CancellationToken cancellationToken)
    {
        var tokens = await auth.RefreshAsync(http.Request.Cookies[RefreshCookieName], cancellationToken);
        if (tokens is null)
        {
            http.Response.Cookies.Delete(RefreshCookieName, RefreshCookie(http, options, null));
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: SessionEndedTitle,
                type: ProblemTypes.Unauthorized);
        }

        SetRefreshCookie(http, options, tokens.RefreshToken);
        return TypedResults.Ok(tokens.Response);
    }

    private static async Task<NoContent> LogoutAsync(
        AuthService auth, HttpContext http, SessionOptions options, CancellationToken cancellationToken)
    {
        await auth.LogoutAsync(http.Request.Cookies[RefreshCookieName], cancellationToken);
        http.Response.Cookies.Delete(RefreshCookieName, RefreshCookie(http, options, null));
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> ConfirmEmailAsync(
        ConfirmEmailRequest request, AuthService auth, CancellationToken cancellationToken)
    {
        await auth.ConfirmEmailAsync(request, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Accepted> ResendConfirmationAsync(
        EmailRequest request, AuthService auth, CancellationToken cancellationToken)
    {
        await auth.ResendConfirmationAsync(request, cancellationToken);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<Accepted> ForgotPasswordAsync(
        EmailRequest request, AuthService auth, CancellationToken cancellationToken)
    {
        await auth.RequestPasswordResetAsync(request, cancellationToken);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<NoContent> ResetPasswordAsync(
        ResetPasswordRequest request, AuthService auth, CancellationToken cancellationToken)
    {
        await auth.ResetPasswordAsync(request, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> ChangePasswordAsync(
        ChangePasswordRequest request, AuthService auth, ICurrentUser currentUser, HttpContext http,
        CancellationToken cancellationToken)
    {
        await auth.ChangePasswordAsync(currentUser.Id, request, http.Request.Cookies[RefreshCookieName], cancellationToken);
        return TypedResults.NoContent();
    }

    private static void SetRefreshCookie(HttpContext http, SessionOptions options, IssuedRefreshToken token) =>
        http.Response.Cookies.Append(RefreshCookieName, token.Value, RefreshCookie(http, options, token.ExpiresAt));

    /// <summary>
    /// The cookie is not readable by scripts (HttpOnly), is sent only to the auth endpoints of this site
    /// (path, SameSite=Strict) and only over HTTPS when the site is served over HTTPS.
    /// </summary>
    private static CookieOptions RefreshCookie(HttpContext http, SessionOptions options, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = options.RefreshCookiePath,
        Expires = expires,
        IsEssential = true,
    };
}
