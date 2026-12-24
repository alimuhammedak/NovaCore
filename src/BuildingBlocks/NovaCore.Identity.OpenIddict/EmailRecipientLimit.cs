using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// A limit per recipient address on the anonymous endpoints that email one (registration, resending the confirmation,
/// the reset link and the reset code), on top of the rate limiter's per-client partitions (S-6, docs/plan/RESEARCH.md
/// R-157). A caller who changes client addresses gets past those, but not past this one: one mailbox can't be flooded, its
/// owner's outstanding reset code can't be replaced over and over, and one address can't fill <see cref="EmailQueue"/>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The rate limiter middleware can't key on the address: a policy's partitioner runs before the endpoint has read
/// the body. So the handlers ask this limit first, with a <see cref="PartitionedRateLimiter{TResource}"/> from
/// <c>System.Threading.RateLimiting</c>, the library the middleware uses.</item>
/// <item>It counts the address the request names, before anything looks the account up, so an address without an account
/// is limited exactly like one with an account: the 429 reveals no account, and a refused request costs no password
/// hash, issues no code and queues no email.</item>
/// <item>The key is Identity's normalized email (<c>UserManager.NormalizeEmail</c>), the form the store looks accounts up
/// by, so a change of case is the same address.</item>
/// <item>The counts live in this process's memory, like the rate limiter's: each instance of a scaled-out host counts
/// its own. A partition goes once its window has passed unused, so only an address of at most
/// <see cref="MaxAddressLength"/> characters gets one.</item>
/// <item>A refusal tells what is left of the address's window, for <c>Retry-After</c>. It depends on when that address
/// was first asked for in the window and on nothing else, so it reveals no account either. .NET 10's
/// <see cref="FixedWindowRateLimiter"/> reports the whole window whenever it refuses (.NET 11 corrects it), an hour here
/// even a second before the end, so the partitions are a <see cref="RecipientWindow"/>.</item>
/// </list>
/// </remarks>
internal sealed class EmailRecipientLimit : IDisposable
{
    /// <summary>
    /// The 429 every refused address gets, whether or not it has an account, with its <c>Retry-After</c>. A new one each
    /// time: the problem details writer fills each response's <c>instance</c> and <c>traceId</c> into the object it writes.
    /// </summary>
    public static ProblemHttpResult TooManyEmails(HttpContext context, TimeSpan retryAfter)
    {
        SetRetryAfter(context.Response, retryAfter);
        return TypedResults.Problem(
            detail: "Too many emails were asked for this address. Try again later.",
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Too many requests",
            type: $"https://httpstatuses.io/{StatusCodes.Status429TooManyRequests}",
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "account.too_many_emails" });
    }

    /// <summary>
    /// Sets <c>Retry-After</c> in whole seconds, rounded up so a client that waits it out isn't early, and at least 1
    /// (RFC 9110 §10.2.3), as the core's rate limiter does.
    /// </summary>
    public static void SetRetryAfter(HttpResponse response, TimeSpan retryAfter) =>
        response.Headers.RetryAfter =
            Math.Max(1, (long)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The longest address the account API takes (<c>MaxLength</c> on the requests' <c>Email</c>, Identity's column).
    /// </summary>
    public const int MaxAddressLength = 256;

    private readonly PartitionedRateLimiter<string> _limiter;
    private readonly TimeSpan _window;

    public EmailRecipientLimit(IOptions<IdentityServerOptions> identity, TimeProvider timeProvider)
    {
        var limit = identity.Value.EmailLimit;
        var permitLimit = limit.PermitLimit;
        var window = _window = TimeSpan.FromSeconds(limit.WindowSeconds);

        _limiter = PartitionedRateLimiter.Create<string, string>(
            address => RateLimitPartition.Get(address, _ => new RecipientWindow(permitLimit, window, timeProvider)),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Counts a request for <paramref name="normalizedEmail"/> and answers whether it may go on; when not,
    /// <paramref name="retryAfter"/> is what is left of the address's window. Call it before the account is looked up.
    /// A key longer than <see cref="MaxAddressLength"/> is refused without a partition, for a whole window: no account
    /// can have it, and every partition stays for its window, so counting such values would let a caller fill the memory
    /// with them (V6e-2). The callers validate the address first; this is the limit's own guard.
    /// </summary>
    public bool TryAcquire(string? normalizedEmail, out TimeSpan retryAfter)
    {
        if (normalizedEmail?.Length > MaxAddressLength)
        {
            retryAfter = _window;
            return false;
        }

        using var lease = _limiter.AttemptAcquire(normalizedEmail ?? string.Empty);
        lease.TryGetMetadata(MetadataName.RetryAfter, out retryAfter);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();

    /// <summary>
    /// One address's fixed window: it opens with the address's first request and, once over, with the next one after it.
    /// It never queues. <see cref="PartitionedRateLimiter{TResource}"/> drops it when it has been over for a while
    /// (<see cref="IdleDuration"/>).
    /// </summary>
    private sealed class RecipientWindow : RateLimiter
    {
        private readonly Lock _lock = new();
        private readonly int _permitLimit;
        private readonly TimeSpan _window;
        private readonly TimeProvider _timeProvider;
        private long _openedAt;
        private int _used;

        public RecipientWindow(int permitLimit, TimeSpan window, TimeProvider timeProvider)
        {
            _permitLimit = permitLimit;
            _window = window;
            _timeProvider = timeProvider;
            _openedAt = timeProvider.GetTimestamp();
        }

        public override TimeSpan? IdleDuration
        {
            get
            {
                lock (_lock)
                {
                    var over = _timeProvider.GetElapsedTime(_openedAt) - _window;
                    return over > TimeSpan.Zero ? over : null;
                }
            }
        }

        public override RateLimiterStatistics? GetStatistics() => null;

        protected override RateLimitLease AttemptAcquireCore(int permitCount)
        {
            lock (_lock)
            {
                var now = _timeProvider.GetTimestamp();
                var left = _window - _timeProvider.GetElapsedTime(_openedAt, now);
                if (left <= TimeSpan.Zero)
                {
                    _openedAt = now;
                    _used = 0;
                    left = _window;
                }

                if (permitCount > _permitLimit - _used)
                    return new Lease(left);

                _used += permitCount;
                return new Lease(retryAfter: null);
            }
        }

        protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AttemptAcquireCore(permitCount));
    }

    /// <summary>Acquired without a <paramref name="retryAfter"/>, refused with one.</summary>
    private sealed class Lease(TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => retryAfter is null;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, [NotNullWhen(true)] out object? metadata)
        {
            metadata = string.Equals(metadataName, MetadataName.RetryAfter.Name, StringComparison.Ordinal) ? retryAfter : null;
            return metadata is not null;
        }
    }
}
