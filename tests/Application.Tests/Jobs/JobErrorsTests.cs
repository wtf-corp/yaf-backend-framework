using Application.Tests.Errors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Core.Results;

namespace Application.Tests.Jobs;

public sealed class JobErrorsTests
{
    [Fact]
    public void Retry_CarriesItsDelay()
    {
        var after = TimeSpan.FromMinutes(5);

        var error = JobErrors.Retry(after);

        error.Code.Should().Be("core.jobs.retry");
        error.Arguments.Should().Contain("After", after);
    }

    [Fact]
    public void Retry_RefusesANegativeDelay()
    {
        var act = () => JobErrors.Retry(TimeSpan.FromSeconds(-1));

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("after");
    }

    [Fact]
    public void Codes_AreTheSixDeclared()
    {
        string[] expected =
        [
            "core.jobs.retry", "core.jobs.abandon", "core.jobs.not_found", "core.jobs.not_parked", "core.jobs.not_open",
            "core.jobs.duplicate_open",
        ];
        using var provider = new ServiceCollection().AddYafApplication(_ => { })
            .Replace(ServiceDescriptor.Singleton<IErrorCatalogAssemblySource>(new FixedAssemblySource(typeof(JobErrors).Assembly)))
            .AddLogging().AddMetrics().BuildServiceProvider();

        var errors = provider.GetRequiredService<IErrorCatalogProvider>().Errors;

        errors.Where(entry => entry.DeclaringType == typeof(JobErrors).FullName).Select(entry => entry.Descriptor.Code)
            .Should().BeEquivalentTo(expected);
    }
}
