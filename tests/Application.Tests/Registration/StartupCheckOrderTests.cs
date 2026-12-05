using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Errors;
using YAF.Application.Registration;
using YAF.Core.Results;

namespace Application.Tests.Registration;

public sealed class StartupCheckOrderTests
{
    [Fact]
    public async Task Start_DuplicateHandler_FailsBeforeAnEarlierHostedServiceStarts()
    {
        var earlier = new StartRecorder();
        using var host = BuildHost(earlier, services =>
        {
            var registrations = (ApplicationRegistrations)services
                .Single(descriptor => descriptor.ServiceType == typeof(ApplicationRegistrations)).ImplementationInstance!;
            registrations.Add(new HandBuiltRegistry([], [typeof(PingQuery)]));
            registrations.Add(new HandBuiltRegistry([], [typeof(PingQuery)]));
        });

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*more than one handler registry*");
        earlier.Started.Should().BeFalse();
    }

    [Fact]
    public async Task Start_DuplicateErrorCode_FailsBeforeAnEarlierHostedServiceStarts()
    {
        var earlier = new StartRecorder();
        using var host = BuildHost(earlier, services => services.Replace(ServiceDescriptor.Singleton<IErrorCatalogProvider>(
            new FixedCatalog(
                new ErrorCatalogEntry(CoreErrors.Uninitialised, "First"),
                new ErrorCatalogEntry(CoreErrors.Uninitialised, "Second")))));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*core.uninitialised*First*Second*");
        earlier.Started.Should().BeFalse();
    }

    [Fact]
    public async Task Start_MissingHandlerAndDuplicateErrorCode_ReportsBoth()
    {
        using var host = BuildHost(new StartRecorder(), services =>
        {
            var registrations = (ApplicationRegistrations)services
                .Single(descriptor => descriptor.ServiceType == typeof(ApplicationRegistrations)).ImplementationInstance!;
            registrations.Add(new HandBuiltRegistry([typeof(PingQuery)], []));
            services.Replace(ServiceDescriptor.Singleton<IErrorCatalogProvider>(new FixedCatalog(
                new ErrorCatalogEntry(CoreErrors.Uninitialised, "First"),
                new ErrorCatalogEntry(CoreErrors.Uninitialised, "Second"))));
        });

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().SatisfyRespectively(
            failure => failure.Should().Match($"*{typeof(PingQuery).FullName}*no handler*"),
            failure => failure.Should().Match("*core.uninitialised*First*Second*"));
    }

    /// <summary>A host with <paramref name="earlier"/> registered before the application layer, then <paramref name="arrange"/> applied.</summary>
    private static IHost BuildHost(StartRecorder earlier, Action<IServiceCollection> arrange)
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddSingleton<IHostedService>(earlier);
        builder.Services.AddYafApplication(_ => { });
        arrange(builder.Services);
        return builder.Build();
    }

    private sealed class StartRecorder : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FixedCatalog(params ErrorCatalogEntry[] errors) : IErrorCatalogProvider
    {
        public IReadOnlyList<ErrorCatalogEntry> Errors { get; } = errors;
    }
}
