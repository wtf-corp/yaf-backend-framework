using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Testing.Integration.Conformance;

// Reads the dead letters of the in-memory transport through the grant of internals of ADR-0042, so that a class deriving the suite over it
// needs no internals of its own. Gives null for another transport.
internal static class InMemoryDeadLetters
{
    public static IReadOnlyList<string>? Read(IMessageTransport transport, string queue) =>
        transport is InMemoryTransport inMemory
            ? [.. inMemory.DeadLetters.Where(letter => letter.Consumer == queue).Select(letter => letter.MessageId?.Value.ToString() ?? string.Empty)]
            : null;
}
