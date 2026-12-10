using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing.Integration.Conformance;
using Xunit.v3;

namespace Testing.Integration.Tests.Conformance;

// The conformance suite's own helpers (06 §6.2; plan 0027, T39). The suite itself runs over the in-memory transport in
// tests/Conformance.InMemory.Tests (T40).
public sealed class InMemoryConformanceTests
{
    // A case whose capability is not declared is reported as skipped, never as passed: the check throws xUnit's dynamic skip.
    [Fact]
    public void Capable_MissingCapability_SkipsTheCase()
    {
        var check = () => Check.Capable(TransportCapabilities.DeadLetter, TransportCapabilities.Ordering);

        check.Should().Throw<InvalidOperationException>().Which.Message.Should().StartWith(DynamicSkipToken.Value).And.Contain("Ordering");
    }

    [Fact]
    public void Capable_DeclaredCapability_RunsTheCase()
    {
        var check = () => Check.Capable(TransportCapabilities.Ordering | TransportCapabilities.DeadLetter, TransportCapabilities.Ordering);

        check.Should().NotThrow();
    }
}
