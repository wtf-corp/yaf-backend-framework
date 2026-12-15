using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using YAF.Application.Jobs;
using YAF.Testing;

namespace Testing.Tests;

public sealed class RecordingJobSchedulerTests
{
    [Fact]
    public void Schedule_IsRecordedWithItsOptions()
    {
        var scheduler = new RecordingJobScheduler();
        var first = new SendReminder("session-1");
        var second = new CloseBooth("hall-b");
        var options = new JobOptions(NotBefore: DateTimeOffset.UnixEpoch, MaxAttempts: 3, Queue: "mail", DeduplicationKey: "dedup-1");

        scheduler.Schedule(first);
        scheduler.Schedule(second, options);

        scheduler.Scheduled().Should().HaveCount(2);
        scheduler.Scheduled()[0].Job.Should().BeSameAs(first);
        scheduler.Scheduled()[0].Options.Should().BeNull();
        scheduler.Scheduled()[1].Job.Should().BeSameAs(second);
        scheduler.Scheduled()[1].Options.Should().BeSameAs(options);
    }

    [Fact]
    public void Scheduled_OfAType_FiltersByType()
    {
        var scheduler = new RecordingJobScheduler();
        var remind = new SendReminder("session-1");
        var close = new CloseBooth("hall-a");
        var remindAgain = new SendReminder("session-2");

        scheduler.Schedule(remind);
        scheduler.Schedule(close);
        scheduler.Schedule(remindAgain);

        scheduler.Scheduled<SendReminder>().Should().Equal(remind, remindAgain);
        scheduler.Scheduled<CloseBooth>().Should().Equal(close);
    }

    [Fact]
    public async Task ScheduleDetachedAsync_IsRecordedToo()
    {
        var scheduler = new RecordingJobScheduler();
        var inUnitOfWork = new SendReminder("session-1");
        var detached = new CloseBooth("hall-a");
        var options = new JobOptions(Timeout: TimeSpan.FromMinutes(1));

        scheduler.Schedule(inUnitOfWork);
        await scheduler.ScheduleDetachedAsync(detached, options, TestContext.Current.CancellationToken);

        scheduler.Scheduled().Should().HaveCount(2);
        scheduler.Scheduled()[1].Job.Should().BeSameAs(detached);
        scheduler.Scheduled()[1].Options.Should().BeSameAs(options);
        scheduler.Scheduled<CloseBooth>().Should().Equal(detached);
    }

    [Fact]
    public void Schedule_Null_Throws()
    {
        var scheduler = new RecordingJobScheduler();

        scheduler.Invoking(s => s.Schedule<SendReminder>(null!)).Should().ThrowExactly<ArgumentNullException>();
        scheduler.Invoking(s => s.ScheduleDetachedAsync<SendReminder>(null!, null, CancellationToken.None))
            .Should().ThrowExactly<ArgumentNullException>();
        scheduler.Scheduled().Should().BeEmpty();
    }

    [Fact]
    public void Recorder_ThrowsInProduction()
    {
        FluentActions.Invoking(() => new RecordingJobScheduler(new Environment(Environments.Production)))
            .Should().ThrowExactly<InvalidOperationException>();
        FluentActions.Invoking(() => new RecordingJobScheduler(new Environment(Environments.Development)))
            .Should().NotThrow();
    }

    [Job("testing.send-reminder")]
    private sealed record SendReminder(string Session) : IJob;

    [Job("testing.close-booth")]
    private sealed record CloseBooth(string Hall) : IJob;

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Testing.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
