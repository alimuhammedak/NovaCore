using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// Sends the provider's emails off the request: an endpoint queues the email and answers at once, and this service hands
/// it to the host's <see cref="IEmailSender"/> in the background, one at a time in the order queued. A response that
/// waited for the mail server would take longer exactly when the address has an account (a new registration, a reset for
/// a confirmed account, a resend for an unconfirmed one), so its timing would reveal the account. OWASP's Forgot
/// Password Cheat Sheet names asynchronous calls for it; ASVS 6.3.8 (docs/plan/RESEARCH.md R-105).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Microsoft's queued background task pattern, a bounded channel read by a <see cref="BackgroundService"/>. Unlike
/// the sample, a full queue doesn't make the writer wait: the waiting would hold up exactly the requests that send an
/// email and reveal accounts again. The email that doesn't fit is dropped and logged; the user asks for it again.</item>
/// <item>The queue lives in memory: an email still in it when the process stops is lost, and the user asks for the link
/// again. A failed send is logged and the next email goes on, and so is one that takes longer than a minute: a mail
/// server that stops answering must not hold up every later email (<c>SmtpClient.Timeout</c> doesn't apply to its
/// asynchronous sends).</item>
/// <item>Neither the address nor the body, link or code, which are credentials, reaches the log.</item>
/// </list>
/// </remarks>
internal sealed partial class EmailQueue(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<EmailQueue> logger)
    : BackgroundService
{
    // Room for a burst far above what the "strict" rate limit lets one client send; full only when the mail server is
    // stuck.
    private const int Capacity = 1000;

    private static readonly TimeSpan SendTimeout = TimeSpan.FromMinutes(1);

    private readonly Channel<AccountEmail> _emails = Channel.CreateBounded<AccountEmail>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    /// <summary>Queues an email without waiting; a full queue drops it and logs that.</summary>
    public void Enqueue(AccountEmail email)
    {
        if (!_emails.Writer.TryWrite(email))
            LogQueueFull(email.Subject);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var email in _emails.Reader.ReadAllAsync(stoppingToken))
            await SendAsync(email, stoppingToken);
    }

    private async Task SendAsync(AccountEmail email, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = new CancellationTokenSource(SendTimeout, timeProvider);
            using var send = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

            // A scope per email: the host's sender may be scoped. A sender that ignores its token is left behind at the
            // timeout; at the host's stop it still gets the host's shutdown time to finish.
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IEmailSender>().SendAsync(email, send.Token).WaitAsync(timeout.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The loop's boundary: an unreachable mail server must not stop the host or the emails after this one. Only
            // the host's own stop gets through.
            LogSendFailed(exception, email.Subject);
        }
    }

    [LoggerMessage(EventId = 32, Level = LogLevel.Error, Message = "Sending an email failed: {Subject}")]
    private partial void LogSendFailed(Exception exception, string subject);

    [LoggerMessage(EventId = 33, Level = LogLevel.Error, Message = "The email queue is full; an email was dropped: {Subject}")]
    private partial void LogQueueFull(string subject);
}
