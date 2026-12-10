using YAF.Infrastructure.Messaging.Transports;
using Xunit.v3;

namespace YAF.Testing.Integration.Conformance;

// The failures and skips of the transport conformance suite. This package references no assertion library: a failure is a
// YafAssertionException, and a skip is xUnit v3's dynamic skip contract, which Assert.Skip uses too.
internal static class Check
{
    public static void That(bool condition, string message)
    {
        if (!condition)
        {
            throw new YafAssertionException(message);
        }
    }

    // Skips the case unless the transport declares the capability it needs: such a case is reported as skipped, never as passed.
    public static void Capable(TransportCapabilities declared, TransportCapabilities needed)
    {
        if (!declared.HasFlag(needed))
        {
            throw new InvalidOperationException($"{DynamicSkipToken.Value}The transport does not declare {needed}.");
        }
    }
}
