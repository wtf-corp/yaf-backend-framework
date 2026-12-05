using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Testing;

namespace Testing.Tests;

public sealed partial class LogAssertTests
{
    private const string Secret = "attendee-0001@example.test";

    private readonly FakeLogCollector _logs = new();

    [Fact]
    public void ContainsNo_ValueInAStateProperty_Throws()
    {
        var logger = Logger();

        Attendee(logger, Secret);

        var act = () => LogAssert.ContainsNo(_logs, Secret);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Tests.Category'").And.Contain("7101").And.Contain("'email'").And.NotContain(Secret);
    }

    [Fact]
    public void ContainsNo_ValueInTheMessage_Throws()
    {
        Logger().Log(LogLevel.Information, new EventId(7102), "plain state", null, (_, _) => $"Registered {Secret}");

        var act = () => LogAssert.ContainsNo(_logs, Secret);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Tests.Category'").And.Contain("7102").And.Contain("message");
    }

    [Fact]
    public void ContainsNo_ValueInAScope_Throws()
    {
        var logger = Logger();
        using (logger.BeginScope(new Dictionary<string, object?> { ["email"] = Secret }))
        {
            Registered(logger, 3);
        }

        var act = () => LogAssert.ContainsNo(_logs, Secret);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Tests.Category'").And.Contain("7103").And.Contain("scope");
    }

    [Fact]
    public void ContainsNo_ValueInAnExceptionMessage_Throws()
    {
        var logger = Logger();
        var exception = new InvalidOperationException("outer", new ArgumentException($"no seat for {Secret}"));

        Failed(logger, exception);

        var act = () => LogAssert.ContainsNo(_logs, Secret);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Tests.Category'").And.Contain("7104").And.Contain("exception");
    }

    [Fact]
    public void ContainsNo_Absent_Passes()
    {
        var logger = Logger();
        var exception = new InvalidOperationException("no seat");
        using (logger.BeginScope(new Dictionary<string, object?> { ["tenant"] = "t1" }))
        {
            Attendee(logger, "attendee-0002@example.test");
            Failed(logger, exception);
        }

        var act = () => LogAssert.ContainsNo(_logs, Secret);

        act.Should().NotThrow();
    }

    private FakeLogger Logger() => new(_logs, "Tests.Category");

    [LoggerMessage(EventId = 7101, Level = LogLevel.Information, Message = "Attendee {email} registered")]
    private static partial void Attendee(ILogger logger, string email);

    [LoggerMessage(EventId = 7103, Level = LogLevel.Information, Message = "{count} registered")]
    private static partial void Registered(ILogger logger, int count);

    [LoggerMessage(EventId = 7104, Level = LogLevel.Error, Message = "Registration failed")]
    private static partial void Failed(ILogger logger, Exception exception);
}
