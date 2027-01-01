using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Security;
using YAF.Http.RateLimiting;

namespace YAF.Http.Authentication;

/// <summary>
/// Failed-credential throttling (<c>09</c> §3; <c>08</c> §6 row "Failed credentials"): each credential that <see cref="BearerEvents"/> or
/// <see cref="ApiKeyAuthenticationHandler"/> refuses counts against the client address, in a fixed window of one minute from the first,
/// up to <see cref="RateLimitingOptions.FailedCredentials"/>. Over the limit they refuse a presented credential unchecked and answer
/// <see cref="ChallengeAsync"/>; the first such request of a window records <c>authn.throttled</c> (<c>09</c> §8). Requests without a
/// remote address share one window.
/// </summary>
/// <remarks>
/// A singleton, in memory per instance. The limit is read on each request; ended windows are removed about once a minute.
/// <para>The limit is approximate under concurrency. The count is read before a credential is checked and raised only when the credential
/// is refused, so the credentials of requests in flight at once from one address can all be checked: a burst can have more bad credentials
/// checked in a window than the limit, by at most the number in flight when the limit is reached. Nothing is reserved for a credential
/// that is being checked, so a valid one is never refused because others are in flight, only once refusals have reached the limit.</para>
/// </remarks>
internal sealed class FailedCredentialThrottle(IOptionsMonitor<RateLimitingOptions> options, TimeProvider timeProvider)
{
    private const string Section = "RateLimiting";

    private static readonly TimeSpan s_window = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);

    private long _nextSweep;

    /// <summary>Registers the throttle and binds <see cref="RateLimitingOptions"/>, reloadable, as <see cref="RateLimitingSetup"/> does.
    /// Calling it again changes nothing.</summary>
    public static void Register(IServiceCollection services)
    {
        if (services.Any(static service => service.ServiceType == typeof(FailedCredentialThrottle)))
        {
            return;
        }

        services.AddYafOptions<RateLimitingOptions>(Section, reloadable: true)
            .Validate(static options => options.FailedCredentials.PermitsPerMinute is not null, $"{Section}:FailedCredentials:PermitsPerMinute must be set.");
        services.AddSingleton<FailedCredentialThrottle>();
    }

    /// <summary>Answers <c>429</c>, <c>Retry-After</c> in whole seconds, rounded up, and <see cref="HttpErrors.CredentialsThrottled"/>.</summary>
    public static Task ChallengeAsync(HttpContext context, TimeSpan retryAfter)
    {
        context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        var mapper = context.RequestServices.GetRequiredService<IProblemDetailsMapper>();
        return TypedResults.Problem(mapper.Map([HttpErrors.CredentialsThrottled.ToError()], context)).ExecuteAsync(context);
    }

    /// <summary>Checks the client before its credential is checked; the first refusal of a window records <c>authn.throttled</c>.</summary>
    /// <returns>How long until the client's window ends; <see langword="null"/> when its credential may be checked.</returns>
    public TimeSpan? Check(HttpContext context, ISecurityEventRecorder recorder)
    {
        var now = timeProvider.GetUtcNow();
        if (!_windows.TryGetValue(Partition(context), out var window))
        {
            return null;
        }

        bool first;
        TimeSpan retryAfter;
        lock (window)
        {
            if (window.End <= now || window.Failures < options.CurrentValue.FailedCredentials.PermitsPerMinute!.Value)
            {
                return null;
            }

            (first, window.Reported, retryAfter) = (!window.Reported, true, window.End - now);
        }

        if (first)
        {
            recorder.Record(new SecurityEvent
            {
                Type = SecurityEventTypes.AuthnThrottled,
                Severity = SecurityEventSeverity.Warning,
                Outcome = SecurityEventOutcome.Denied,
                Reason = HttpErrors.CredentialsThrottled.Code,
            });
        }

        return retryAfter;
    }

    /// <summary>Counts a refused credential against the client of <paramref name="context"/>.</summary>
    public void Count(HttpContext context)
    {
        var now = timeProvider.GetUtcNow();
        var counted = false;
        while (!counted)
        {
            var window = _windows.GetOrAdd(Partition(context), static _ => new Window());
            lock (window)
            {
                // Unless the sweep removed it between the lookup and the lock; then count in the window that replaces it.
                if (!window.Removed)
                {
                    if (window.End <= now)
                    {
                        (window.End, window.Failures, window.Reported) = (now + s_window, 0, false);
                    }

                    window.Failures++;
                    counted = true;
                }
            }
        }

        var next = Interlocked.Read(ref _nextSweep);
        if (now.UtcTicks >= next && Interlocked.CompareExchange(ref _nextSweep, (now + s_window).UtcTicks, next) == next)
        {
            foreach (var (partition, window) in _windows)
            {
                lock (window)
                {
                    window.Removed = window.End <= now && _windows.TryRemove(KeyValuePair.Create(partition, window));
                }
            }
        }
    }

    // The partition of requests without a remote address is one shared window, so that a missing address is no way around the limit.
    private static string Partition(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "none";

    // One partition's window, guarded by its own lock. A new window has ended already, so its first count starts it.
    private sealed class Window
    {
        public DateTimeOffset End { get; set; }

        public int Failures { get; set; }

        public bool Reported { get; set; }

        public bool Removed { get; set; }
    }
}
