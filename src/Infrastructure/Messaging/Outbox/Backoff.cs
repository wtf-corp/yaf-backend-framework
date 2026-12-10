using System.Security.Cryptography;

namespace YAF.Infrastructure.Messaging.Outbox;

// How long the relay leaves a row whose publish failed before it claims it again (06 §3.1 step 3; plan 0027, "The relay"): exponential with
// full jitter, capped at 5 minutes. It is the one layer of retries on the relay's call path (12 §7); the transport does not retry beneath it.
internal static class Backoff
{
    public static readonly TimeSpan Cap = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan s_first = TimeSpan.FromSeconds(1);

    // The longest delay after the given failed attempts: 1 s after the first, doubling with each further one, up to the cap.
    public static TimeSpan Ceiling(int attempts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempts);
        var ceiling = s_first * (1L << Math.Min(attempts - 1, 20));
        return ceiling < Cap ? ceiling : Cap;
    }

    // A uniform draw between zero and the ceiling, to the millisecond, so that rows failed together are not retried together.
    public static TimeSpan Delay(int attempts) =>
        TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32((int)Ceiling(attempts).TotalMilliseconds + 1));
}
