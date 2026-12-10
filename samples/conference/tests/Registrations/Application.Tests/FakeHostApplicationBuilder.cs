using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace YAF.Samples.Conference.Registrations.Application.Tests;

/// <summary>
/// A host builder that holds a service collection and nothing else, built on the abstractions of the shared framework so that the tests
/// need no Microsoft.Extensions.Hosting package (specs/0013-thin-slice/plan.md, decision log 2026-11-30, #438). The module under test reads
/// only <see cref="Services"/>; the other members are not set.
/// </summary>
internal sealed class FakeHostApplicationBuilder : IHostApplicationBuilder
{
    public IDictionary<object, object> Properties { get; } = new Dictionary<object, object>();

    public IConfigurationManager Configuration => null!;

    public IHostEnvironment Environment => null!;

    public ILoggingBuilder Logging => null!;

    public IMetricsBuilder Metrics => null!;

    public IServiceCollection Services { get; } = new ServiceCollection();

    public void ConfigureContainer<TContainerBuilder>(IServiceProviderFactory<TContainerBuilder> factory, Action<TContainerBuilder>? configure = null)
        where TContainerBuilder : notnull => throw new NotSupportedException("The fake builder has no container to configure.");
}
