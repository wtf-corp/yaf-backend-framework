using System.Collections.Concurrent;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Testing.Integration.Conformance;

// Records what a subscription's handler got, in the order the handler started and when, and how many handlers ran at once. Each handler
// waits for until, when given, and then for hold, before it answers.
internal sealed class Received(TimeSpan hold = default, Task? until = null)
{
    private readonly ConcurrentQueue<(IncomingMessage Message, DateTimeOffset At)> _messages = new();
    private readonly Lock _gate = new();
    private int _active;

    public int MostAtOnce { get; private set; }

    public int Finished { get; private set; }

    public DateTimeOffset? FirstAt => _messages.TryPeek(out var first) ? first.At : null;

    public IReadOnlyList<string> Ids => [.. _messages.Select(entry => entry.Message.Id)];

    public IReadOnlyList<IncomingMessage> Of(string id) => [.. _messages.Select(entry => entry.Message).Where(message => message.Id == id)];

    // A handler that records the message and answers as answer says; an exception of answer is the handler's failure.
    public MessageHandler Answer(Func<IncomingMessage, Settlement> answer) => async (message, _) =>
    {
        _messages.Enqueue((message, TimeProvider.System.GetUtcNow()));
        lock (_gate)
        {
            MostAtOnce = Math.Max(MostAtOnce, ++_active);
        }

        try
        {
            await (until ?? Task.CompletedTask).ConfigureAwait(false);
            await Task.Delay(hold, TimeProvider.System, CancellationToken.None).ConfigureAwait(false);
            return answer(message);
        }
        finally
        {
            lock (_gate)
            {
                (_active, Finished) = (_active - 1, Finished + 1);
            }
        }
    };

    public Task CountAsync(int count, TimeSpan timeout, CancellationToken ct) => Eventually.Async(
        () =>
        {
            Check.That(Ids.Count >= count, $"Expected {count} deliveries within {timeout}; got {Ids.Count}.");
            return Task.CompletedTask;
        },
        timeout,
        ct);
}
