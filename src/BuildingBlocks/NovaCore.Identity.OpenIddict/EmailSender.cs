using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// Sends the provider's transactional emails, such as the email confirmation link. Outside Development the host must
/// register one (SMTP, a mail API, ...): the host does not start without it. The provider calls it in the background,
/// one email at a time, after the request has been answered, so a slow mail server doesn't show in the response time;
/// an exception is logged and the next email goes on. A send gets one minute: then its token is cancelled, the failure is
/// logged and the next email goes on, whether or not the sender has stopped. Pass the token on to the mail client.
/// </summary>
public interface IEmailSender
{
    /// <summary>Sends an HTML email.</summary>
    /// <param name="toEmail">The recipient's address.</param>
    /// <param name="subject">The subject line.</param>
    /// <param name="htmlBody">The HTML body. It may contain a confirmation link, which is a credential.</param>
    /// <param name="cancellationToken">Cancels the send: the host stops, or the send took longer than a minute.</param>
    /// <returns>A task that completes when the email is handed over.</returns>
    Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends one of the provider's emails. This is the member the provider calls; by default it passes the provider's
    /// own text to <see cref="SendAsync(string, string, string, CancellationToken)"/>. Implement it to write the email in
    /// the project's words from <see cref="AccountEmail.Kind"/> and <see cref="AccountEmail.Link"/> or
    /// <see cref="AccountEmail.Code"/>. A sender that wraps another one implements both, or the wrapped one only gets
    /// the text.
    /// </summary>
    /// <param name="email">The email. Its link, code and body are credentials: don't log them.</param>
    /// <param name="cancellationToken">Cancels the send: the host stops, or the send took longer than a minute.</param>
    /// <returns>A task that completes when the email is handed over.</returns>
    Task SendAsync(AccountEmail email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);

        return SendAsync(email.ToEmail, email.Subject, email.HtmlBody, cancellationToken);
    }
}

/// <summary>
/// Development only: writes the email, confirmation link included, to the log instead of sending it, so the flow works
/// locally without a mail server.
/// </summary>
internal sealed partial class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
    {
        LogEmail(toEmail, subject, htmlBody);
        return Task.CompletedTask;
    }

    [LoggerMessage(EventId = 31, Level = LogLevel.Information, Message = "DEV EMAIL → {To} | {Subject}\n{Body}")]
    private partial void LogEmail(string to, string subject, string body);
}

/// <summary>
/// Stops the host outside Development when no <see cref="IEmailSender"/> is registered, instead of failing the first
/// registration. Runs once the container is built, so it also sees a sender the host registered after the add-on.
/// </summary>
internal sealed class EmailSenderStartupCheck(IHostEnvironment environment, IServiceProviderIsService registrations)
    : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment() && !registrations.IsService(typeof(IEmailSender)))
            throw new InvalidOperationException(
                $"No {nameof(IEmailSender)} is registered for the '{environment.EnvironmentName}' environment. "
                + $"{nameof(LoggingEmailSender)} is Development-only because it writes emails, confirmation links included, "
                + $"to the log. Register a real {nameof(IEmailSender)} (SMTP, a mail API, ...) in the host.");

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
