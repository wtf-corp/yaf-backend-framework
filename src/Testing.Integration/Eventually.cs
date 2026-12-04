using System.Runtime.ExceptionServices;

namespace YAF.Testing.Integration;

/// <summary>Polls an assertion about work that completes in the background, such as a relayed message or a projection (15 §3.2).</summary>
public static class Eventually
{
    private static readonly TimeSpan s_interval = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Runs <paramref name="assert"/> until it completes without an exception. Once <paramref name="timeout"/> has passed, the failure of the
    /// last attempt is thrown as it was. The assertion runs at least once; the wait between attempts is real time, not the host's test clock.
    /// </summary>
    /// <param name="assert">The assertion; an exception it throws is a failed attempt.</param>
    /// <param name="timeout">How long to keep trying. Zero runs the assertion once.</param>
    /// <param name="ct">Stops the polling with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>A task that completes when an attempt has passed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative.</exception>
    /// <example>
    /// <code>
    /// await Eventually.Async(async () => (await client.GetAsync(uri, ct)).StatusCode.Should().Be(HttpStatusCode.OK), TimeSpan.FromSeconds(5), ct);
    /// </code>
    /// </example>
    public static async Task Async(Func<Task> assert, TimeSpan timeout, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assert);
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        var time = TimeProvider.System;
        var started = time.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            ExceptionDispatchInfo failure;
            try
            {
                await assert().ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException("The polling was cancelled.", exception, ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }

            var remaining = timeout - time.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
            {
                failure.Throw();
            }

            await Task.Delay(remaining < s_interval ? remaining : s_interval, time, ct).ConfigureAwait(false);
        }
    }
}
