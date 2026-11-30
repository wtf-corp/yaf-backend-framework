using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Paging;

// AddYafDbContext reads Paging:MaxLimit and checks it at startup (05 §3); the hosts are built over a connection string that is never opened.
public sealed class PagingOptionsTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    public Task Start_MaxLimitBelowOne_Fails(string maxLimit) => FailsAtStartupAsync(maxLimit);

    [Theory]
    [InlineData("many")]
    [InlineData("2.5")]
    public Task Start_MaxLimitNotANumber_Fails(string maxLimit) => FailsAtStartupAsync(maxLimit);

    [Theory]
    [InlineData(null, 200)]
    [InlineData("50", 50)]
    public void MaxLimit_IsReadFromTheSection(string? maxLimit, int expected)
    {
        using var host = Build(maxLimit);

        host.Services.GetRequiredService<IOptions<PagingOptions>>().Value.MaxLimit.Should().Be(expected);
    }

    private static async Task FailsAtStartupAsync(string maxLimit)
    {
        using var host = Build(maxLimit);

        var act = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(false)).WithMessage("*Paging:MaxLimit*");
    }

    private static IHost Build(string? maxLimit)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", "Host=localhost;Database=unused"),
            KeyValuePair.Create("Paging:MaxLimit", maxLimit),
        ]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.AddYafPostgres<CourseContext>("courses");
        return builder.Build();
    }
}
