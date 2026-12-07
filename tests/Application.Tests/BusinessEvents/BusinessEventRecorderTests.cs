using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.BusinessEvents;
using YAF.Core.Ids;

namespace Application.Tests.BusinessEvents;

public sealed class BusinessEventRecorderTests
{
    private static readonly UserId s_subject = UserId.From(Guid.Parse("6d1f3a2b-4c5e-4f70-8a9b-0c1d2e3f4a05"));

    [Fact]
    public void AddYafApplication_NoStore_RegistersTheNoOpRecorder()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddMetrics()
            .AddYafApplication(_ => { })
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = provider.CreateScope();

        var recorder = scope.ServiceProvider.GetRequiredService<IBusinessEventRecorder>();

        recorder.Should().BeOfType<NullBusinessEventRecorder>();
    }

    [Fact]
    public void Record_NoOpRecorder_DoesNothing()
    {
        var recorder = new NullBusinessEventRecorder();

        var record = () => recorder.Record(new BusinessEvent("session.published", s_subject));

        record.Should().NotThrow();
    }

    [Fact]
    public void AddYafApplication_RecorderRegisteredFirst_IsKept()
    {
        var recorder = new RecordingRecorder();
        var services = new ServiceCollection().AddSingleton<IBusinessEventRecorder>(recorder);

        services.AddYafApplication(_ => { });

        services.Where(descriptor => descriptor.ServiceType == typeof(IBusinessEventRecorder))
            .Should().ContainSingle().Which.ImplementationInstance.Should().BeSameAs(recorder);
    }

    [Fact]
    public void AddYafApplication_Twice_RegistersOneRecorder()
    {
        var services = new ServiceCollection();

        services.AddYafApplication(_ => { }).AddYafApplication(_ => { });

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IBusinessEventRecorder));
    }

    [Fact]
    public void BusinessEvent_Constructor_KeepsCodeSubjectAndData()
    {
        var data = new { Track = "Backend" };

        var businessEvent = new BusinessEvent("registration.confirmed", s_subject, data);

        businessEvent.Code.Should().Be("registration.confirmed");
        businessEvent.SubjectId.Should().Be(s_subject.Value);
        businessEvent.Data.Should().BeSameAs(data);
    }

    [Fact]
    public void BusinessEvent_NoSubjectOrData_LeavesThemEmpty()
    {
        var businessEvent = new BusinessEvent("catalog.session_type.added");

        businessEvent.SubjectId.Should().BeNull();
        businessEvent.Data.Should().BeNull();
    }

    [Theory]
    [InlineData("published")]
    [InlineData("Session.Published")]
    [InlineData("session..published")]
    [InlineData(".session.published")]
    [InlineData("session.published.")]
    [InlineData("session.published now")]
    [InlineData("session.1published")]
    [InlineData("")]
    public void BusinessEvent_CodeNotDotted_Throws(string code)
    {
        var create = () => new BusinessEvent(code);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("code");
    }

    [Fact]
    public void BusinessEvent_NullCode_Throws()
    {
        var create = () => new BusinessEvent(null!);

        create.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("code");
    }

    private sealed class RecordingRecorder : IBusinessEventRecorder
    {
        public void Record(BusinessEvent businessEvent)
        {
        }
    }
}
