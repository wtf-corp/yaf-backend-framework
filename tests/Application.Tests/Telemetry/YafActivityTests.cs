using System.Diagnostics;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Telemetry;
using YAF.Core.Classification;
using YAF.Testing;

namespace Application.Tests.Telemetry;

public sealed class YafActivityTests
{
    private const string Email = "attendee-0001@example.test";

    [Fact]
    [Control("S6")]
    public void SetTag_PersonalValueWithoutAPolicy_IsErased()
    {
        var yafActivity = new YafActivity(new ErasingRedactorProvider());
        using var activity = new Activity("test");
        activity.Start();

        yafActivity.SetTag("yaf.test.email", Email, YafTaxonomy.Personal);

        activity.GetTagItem("yaf.test.email").Should().Be(string.Empty);
        activity.Tags.Should().NotContain(tag => (tag.Value ?? string.Empty).Contains(Email, StringComparison.Ordinal));
    }

    [Fact]
    public void SetTag_InternalValue_IsSetAsIs()
    {
        var yafActivity = new YafActivity(new ErasingRedactorProvider());
        using var activity = new Activity("test");
        activity.Start();

        yafActivity.SetTag("yaf.test.count", 42, YafTaxonomy.Internal);

        activity.GetTagItem("yaf.test.count").Should().Be(42);
    }

    [Fact]
    public void SetTag_NoCurrentActivity_DoesNothing()
    {
        var redactors = new CountingRedactorProvider();
        var yafActivity = new YafActivity(redactors);
        Activity.Current = null;

        yafActivity.SetTag("yaf.test.email", Email, YafTaxonomy.Personal);

        Activity.Current.Should().BeNull();
        redactors.Calls.Should().Be(0);
    }

    [Fact]
    public void AddYafApplication_RegistersTheFallbackOnlyWhenNoProviderExists()
    {
        var own = new CountingRedactorProvider();

        using var withoutProvider = new ServiceCollection().AddYafApplication(_ => { }).BuildServiceProvider();
        using var withProvider = new ServiceCollection().AddSingleton<IRedactorProvider>(own).AddYafApplication(_ => { }).BuildServiceProvider();

        withoutProvider.GetRequiredService<IRedactorProvider>().Should().BeOfType<ErasingRedactorProvider>();
        withoutProvider.GetRequiredService<YafActivity>().Should().NotBeNull();
        withProvider.GetRequiredService<IRedactorProvider>().Should().BeSameAs(own);
    }

    private sealed class CountingRedactorProvider : IRedactorProvider
    {
        public int Calls { get; private set; }

        public Redactor GetRedactor(DataClassificationSet classifications)
        {
            Calls++;
            return NullRedactor.Instance;
        }
    }
}
