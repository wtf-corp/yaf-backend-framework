using System.Reflection;
using YAF.Application.Jobs;
using YAF.Core.Ids;

namespace Application.Tests.Jobs;

public sealed class JobContractTests
{
    private static readonly Guid s_id = Guid.Parse("0193b1c4-7a2e-7c41-9f0e-2b6d5a8c1e01");

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void JobAttribute_RefusesAnEmptyName(string name)
    {
        var create = () => new JobAttribute(name);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void JobAttribute_RefusesANullName()
    {
        var create = () => new JobAttribute(null!);

        create.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void JobAttribute_KeepsItsName() =>
        new JobAttribute("catalog.send-session-reminder").Name.Should().Be("catalog.send-session-reminder");

    [Fact]
    public void JobAttribute_Usage_IsClassesNotInherited()
    {
        var usage = typeof(JobAttribute).GetCustomAttribute<AttributeUsageAttribute>();

        usage.Should().NotBeNull();
        usage!.ValidOn.Should().Be(AttributeTargets.Class);
        usage.AllowMultiple.Should().BeFalse();
        usage.Inherited.Should().BeFalse();
    }

    [Fact]
    public void JobOptions_DefaultsAreAllNull()
    {
        var options = new JobOptions();

        options.NotBefore.Should().BeNull();
        options.MaxAttempts.Should().BeNull();
        options.Queue.Should().BeNull();
        options.DeduplicationKey.Should().BeNull();
        options.Timeout.Should().BeNull();
    }

    [Fact]
    public void JobOptions_RefusesANegativeTimeoutAndZeroAttempts()
    {
        var negativeTimeout = () => new JobOptions(Timeout: TimeSpan.FromSeconds(-1));
        var zeroAttempts = () => new JobOptions(MaxAttempts: 0);
        var negativeTimeoutWith = () => new JobOptions() with { Timeout = TimeSpan.FromSeconds(-1) };
        var zeroAttemptsWith = () => new JobOptions() with { MaxAttempts = 0 };

        negativeTimeout.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("Timeout");
        zeroAttempts.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("MaxAttempts");
        negativeTimeoutWith.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("Timeout");
        zeroAttemptsWith.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("MaxAttempts");
    }

    [Fact]
    public void JobOptions_KeepsItsValues()
    {
        var notBefore = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

        var options = new JobOptions(notBefore, 3, "maintenance", "session-42", TimeSpan.Zero);

        options.Should().Be(new JobOptions(NotBefore: notBefore, MaxAttempts: 3, Queue: "maintenance", DeduplicationKey: "session-42", Timeout: TimeSpan.Zero));
        options.MaxAttempts.Should().Be(3);
        options.Timeout.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void JobContext_KeepsIdNameQueueAndAttempt()
    {
        var context = new JobContext(JobId.From(s_id), "catalog.send-session-reminder", "default", 2);

        context.JobId.Should().Be(JobId.From(s_id));
        context.Name.Should().Be("catalog.send-session-reminder");
        context.Queue.Should().Be("default");
        context.Attempt.Should().Be(2);
    }
}
