using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Migrator;

// Persistence:DisableRowLevelSecurity is an unsafe option that AddYafDbContext registers, false by default (05 §4 item 2 as amended by
// plan 0020, Q5; 09 §9; 10 §2). The hosts are built over a connection string that is never opened.
public sealed class RowLevelSecuritySwitchTests
{
    private const string Switch = "Persistence:DisableRowLevelSecurity";

    [Fact]
    public void PersistenceOptions_Defaults_AreValid()
    {
        using var host = Build(Environments.Development);
        var validators = host.Services.GetServices<IValidateOptions<PersistenceOptions>>().ToList();

        validators.Should().NotBeEmpty();
        validators.Should().AllSatisfy(validator => validator.Validate(Options.DefaultName, new PersistenceOptions()).Succeeded.Should().BeTrue());
        host.Services.GetRequiredService<IOptions<PersistenceOptions>>().Value.DisableRowLevelSecurity.Should().BeFalse();
    }

    [Fact]
    [Control("S7")]
    public void Switch_IsRegisteredAsUnsafe()
    {
        using var host = Build(Environments.Development);

        host.Services.GetRequiredService<UnsafeOptionsRegistry>().Entries.Keys.Should().Contain(Switch);
    }

    // AddYafPostgres alone, without AddYafApplication, still refuses the switch (plan 0020, fix round 1 on #963, F1).
    [Fact]
    [Control("S7")]
    public async Task Production_SwitchOnNotAcknowledged_WithoutAddYafApplication_Fails()
    {
        using var host = Build(Environments.Production, (Switch, "true"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should()
            .ContainSingle(failure => failure.StartsWith("unsafe-options: ", StringComparison.Ordinal))
            .Which.Should().Contain(Switch).And.Contain("Security:AcknowledgedUnsafe");
    }

    private static IHost Build(string environment, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:courses", "Host=localhost;Database=unused;SSL Mode=VerifyFull")]);
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create<string, string?>(setting.Key, setting.Value)));
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        return builder.Build();
    }
}
