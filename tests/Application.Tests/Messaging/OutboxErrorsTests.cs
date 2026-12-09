using YAF.Application.Messaging;
using YAF.Core.Results;

namespace Application.Tests.Messaging;

public sealed class OutboxErrorsTests
{
    [Fact]
    public void NotParked_IsAConflictWithItsCode()
    {
        var descriptor = OutboxErrors.NotParked;

        descriptor.Code.Should().Be("core.outbox.not_parked");
        descriptor.Kind.Should().Be(ErrorKind.Conflict);
    }

    [Fact]
    public void NotFound_IsNotFoundWithItsCode()
    {
        var descriptor = OutboxErrors.NotFound;

        descriptor.Code.Should().Be("core.outbox.not_found");
        descriptor.Kind.Should().Be(ErrorKind.NotFound);
    }
}
