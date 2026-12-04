using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// The polling helper of 15 §3.2: it re-runs an assertion until it passes, throws the last failure once the timeout has passed, and stops when
// the caller cancels (plan 0020, T42).
public sealed class EventuallyTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Async_PassesOnTheThirdTry_Returns()
    {
        var tries = 0;

        await Eventually.Async(
            () =>
            {
                tries++;
                return tries < 3 ? throw new InvalidOperationException($"try {tries}") : Task.CompletedTask;
            },
            TimeSpan.FromSeconds(10),
            _ct).ConfigureAwait(true);

        tries.Should().Be(3);
    }

    [Fact]
    public async Task Async_NeverPasses_ThrowsTheLastFailureAfterTheTimeout()
    {
        var tries = 0;
        var started = TimeProvider.System.GetTimestamp();

        var poll = () => Eventually.Async(
            () => throw new InvalidOperationException($"try {++tries}"),
            TimeSpan.FromMilliseconds(300),
            _ct);

        var thrown = await poll.Should().ThrowExactlyAsync<InvalidOperationException>().ConfigureAwait(true);
        thrown.Which.Message.Should().Be($"try {tries}");
        tries.Should().BeGreaterThan(1);
        TimeProvider.System.GetElapsedTime(started).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public async Task Async_Cancelled_Throws()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var tries = 0;

        var poll = () => Eventually.Async(
            async () =>
            {
                if (++tries == 2)
                {
                    await cancellation.CancelAsync().ConfigureAwait(false);
                }

                throw new InvalidOperationException("not yet");
            },
            TimeSpan.FromMinutes(1),
            cancellation.Token);

        await poll.Should().ThrowAsync<OperationCanceledException>().ConfigureAwait(true);
        tries.Should().Be(2);
    }
}
