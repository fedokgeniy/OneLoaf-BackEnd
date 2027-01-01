using Microsoft.Extensions.Logging;
using OneLoaf.Domain;
using OneLoaf.Messaging;
using OneLoaf.Messaging.Contracts;

namespace OneLoaf.Notification.Application.Account;

/// <summary>
/// Sends the letters with one-time links of an account by e-mail. A failed delivery is retried by the broker; without
/// a mail server the letter is skipped with a warning.
/// </summary>
public sealed partial class AccountLinkMailer(
    IRecipientDirectory recipients,
    IEnumerable<INotificationChannel> channels,
    NotificationOptions options,
    ILogger<AccountLinkMailer> logger)
{
    /// <summary>Sends the letter built for the page and the token.</summary>
    public async Task SendAsync(Guid userId, string page, string token, Func<string, NotificationMessage> build,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(build);
        var recipient = await recipients.GetAsync(userId, cancellationToken);
        if (recipient is null)
        {
            return;
        }

        var link = $"{options.WebBaseUrl.TrimEnd('/')}/{page}?token={Uri.EscapeDataString(token)}";
        var email = channels.First(c => c.Channel == ReminderChannel.Email);
        if (await email.SendAsync(recipient, build(link), cancellationToken) == DeliveryOutcome.NoTarget)
        {
            LogNotConfigured(logger, userId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "E-mail is not configured (Smtp__Host is empty): the account letter for user {UserId} was not sent")]
    private static partial void LogNotConfigured(ILogger logger, Guid userId);
}

/// <summary>Texts of the account letters.</summary>
public static class AccountLinkTemplates
{
    /// <summary>Page of the web application that confirms the e-mail address.</summary>
    public const string ConfirmEmailPage = "confirm-email";

    /// <summary>Page of the web application that sets a new password.</summary>
    public const string ResetPasswordPage = "reset-password";

    /// <summary>"Confirm your e-mail address".</summary>
    public static NotificationMessage ConfirmEmail(string link) => new(
        "Confirm your e-mail address for OneLoaf",
        $"Welcome to OneLoaf!\n\nOpen this link to confirm your e-mail address and sign in:\n{link}\n\n" +
        "The link works once and for 24 hours. If you did not create an account, ignore this letter.",
        null,
        "account-confirm-email");

    /// <summary>"Set a new password".</summary>
    public static NotificationMessage ResetPassword(string link) => new(
        "Set a new password for OneLoaf",
        $"Open this link to set a new password:\n{link}\n\n" +
        "The link works once and for one hour. If you did not ask for it, ignore this letter: your password stays the same.",
        null,
        "account-reset-password");
}

/// <summary>Letter with the confirmation link of a new account.</summary>
public sealed class EmailConfirmationRequestedConsumer(AccountLinkMailer mailer) : IIntegrationEventConsumer<EmailConfirmationRequested>
{
    /// <inheritdoc />
    public Task HandleAsync(EmailConfirmationRequested integrationEvent, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return mailer.SendAsync(integrationEvent.UserId, AccountLinkTemplates.ConfirmEmailPage, integrationEvent.Token,
            AccountLinkTemplates.ConfirmEmail, cancellationToken);
    }
}

/// <summary>Letter with the link that sets a new password.</summary>
public sealed class PasswordResetRequestedConsumer(AccountLinkMailer mailer) : IIntegrationEventConsumer<PasswordResetRequested>
{
    /// <inheritdoc />
    public Task HandleAsync(PasswordResetRequested integrationEvent, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return mailer.SendAsync(integrationEvent.UserId, AccountLinkTemplates.ResetPasswordPage, integrationEvent.Token,
            AccountLinkTemplates.ResetPassword, cancellationToken);
    }
}
