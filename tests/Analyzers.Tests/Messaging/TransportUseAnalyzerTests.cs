using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Messaging;

namespace Analyzers.Tests.Messaging;

public sealed class TransportUseAnalyzerTests
{
    private const string Usings = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using YAF.Infrastructure.Messaging.Transports;

        namespace Probe;

        """;

    private const string Handler = Usings + """
        public sealed class NotifyHandler(IMessageTransport transport)
        {
            public ValueTask HandleAsync(OutgoingMessage message, CancellationToken ct) => transport.PublishAsync(message, ct);
        }
        """;

    // The conformance suite as YAF.Testing.Integration declares it, reduced to what a deriving class needs.
    private const string ConformanceSuite = """
        using System.Threading.Tasks;
        using YAF.Infrastructure.Messaging.Transports;

        namespace YAF.Testing.Integration;

        public abstract class TransportConformance
        {
            protected abstract ValueTask<IMessageTransport> CreateTransportAsync();
        }
        """;

    private const string DerivingSuite = Usings + """
        public sealed class OwnTransportConformance(IServiceProvider services) : YAF.Testing.Integration.TransportConformance
        {
            protected override ValueTask<IMessageTransport> CreateTransportAsync()
            {
                var transport = services.GetRequiredKeyedService<IMessageTransport>("Own");
                _ = transport.Name;
                return ValueTask.FromResult(transport);
            }
        }
        """;

    [Fact]
    public async Task HandlerThatInjectsTheTransport_IsReported()
    {
        using var result = await RunAsync(Handler, "Conference.Registrations.Application");

        result.Diagnostics.Select(Describe).Should().BeEquivalentTo(
            "YAF6001 YAF.Messaging IMessageTransport: 'Probe.NotifyHandler' uses the message transport; publish through the outbox and "
            + "consume through an integration event handler",
            "YAF6001 YAF.Messaging PublishAsync: 'Probe.NotifyHandler' uses the message transport; publish through the outbox and "
            + "consume through an integration event handler");
        result.Diagnostics.Should().OnlyContain(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task EveryKindOfUse_IsReported()
    {
        const string source = Usings + """
            public sealed class Holder
            {
                private readonly IMessageTransport? _field = null;

                public IMessageTransport? Property => _field;

                public static IMessageTransport Pass(IMessageTransport parameter)
                {
                    var local = parameter;
                    return local;
                }
            }
            """;

        using var result = await RunAsync(source, "Conference.Catalog.Infrastructure");

        result.Diagnostics.Select(Text).Should().BeEquivalentTo(
            "IMessageTransport", "IMessageTransport", "IMessageTransport", "IMessageTransport", "var");
    }

    [Fact]
    public async Task KeyedLookupOfTheTransport_IsReported()
    {
        const string source = Usings + """
            public static class Lookup
            {
                public static object Keyed(IServiceProvider services) => services.GetRequiredKeyedService<IMessageTransport>("InMemory");

                public static object Plain(IServiceProvider services) => services.GetRequiredService<IMessageTransport>();
            }
            """;

        using var result = await RunAsync(source, "Conference.Catalog.Api");

        result.Diagnostics.Select(Text).Should().Equal("IMessageTransport", "IMessageTransport");
    }

    [Fact]
    public async Task MessageTypes_AreNotReported()
    {
        const string source = Usings + """
            public static class Messages
            {
                public static OutgoingMessage Create() => new("id", "type", ReadOnlyMemory<byte>.Empty);

                public static string Name(OutgoingMessage message) => message.Id;
            }
            """;

        using var result = await RunAsync(source, "Conference.Catalog.Application");

        result.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("YAF.Infrastructure")]
    [InlineData("YAF.Testing.Integration")]
    [InlineData("YAF.Messaging.RabbitMq")]
    public async Task AdapterAssembly_IsNotReported(string assemblyName)
    {
        using var result = await RunAsync(Handler, assemblyName);

        result.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("YAF.Infrastructure.Extras")]
    [InlineData("YAF.InfrastructureTools")]
    [InlineData("YAF.Messaging")]
    public async Task AssemblyNamedLikeYafInfrastructureButLonger_IsReported(string assemblyName)
    {
        using var result = await RunAsync(Handler, assemblyName);

        result.Diagnostics.Should().HaveCount(2).And.OnlyContain(diagnostic => diagnostic.Id == "YAF6001");
    }

    [Fact]
    public async Task OwnTransportImplementation_IsNotReported()
    {
        const string source = Usings + """
            public sealed class LoggingTransport(IMessageTransport inner) : IMessageTransport
            {
                public string Name => inner.Name;
                public TransportCapabilities Capabilities => inner.Capabilities;
                public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => inner.PublishAsync(message, ct);
                public ValueTask PublishBatchAsync(System.Collections.Generic.IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) =>
                    inner.PublishBatchAsync(messages, ct);
                public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) => inner.Subscribe(spec, onMessage);
                public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct) => inner.EnsureTopologyAsync(mode, ct);
                public ValueTask<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(CancellationToken ct) =>
                    inner.CheckHealthAsync(ct);

                public static void Register(IServiceCollection services) =>
                    services.AddKeyedSingleton<IMessageTransport>("Logging", (provider, _) => new LoggingTransport(provider.GetRequiredKeyedService<IMessageTransport>("InMemory")));
            }
            """;

        using var result = await RunAsync(source, "Conference.Catalog.Infrastructure");

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task TypeDerivingTheConformanceSuite_IsNotReported()
    {
        using var suite = await GeneratorHarness.RunAsync(ConformanceSuite, assemblyName: "YAF.Testing.Integration");

        using var result = await RunAsync(DerivingSuite, "Conference.OwnTransport.Tests", suite);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task OtherTypeOfThatAssembly_IsReported()
    {
        const string source = DerivingSuite + """

            public static class Helper
            {
                public static object Find(IServiceProvider services) => services.GetRequiredKeyedService<IMessageTransport>("Own");
            }
            """;
        using var suite = await GeneratorHarness.RunAsync(ConformanceSuite, assemblyName: "YAF.Testing.Integration");

        using var result = await RunAsync(source, "Conference.OwnTransport.Tests", suite);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF6001 YAF.Messaging IMessageTransport: 'Probe.Helper' uses the message transport; publish through "
            + "the outbox and consume through an integration event handler");
    }

    [Fact]
    public async Task AssemblyThatYafInfrastructureGrantsItsInternals_IsNotReported()
    {
        using var result = await RunAsync(Handler, "Infrastructure.Tests");

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task TestAssemblyWithoutTheGrant_IsReported()
    {
        using var result = await RunAsync(Handler, "Testing.Integration.Tests");

        result.Diagnostics.Should().HaveCount(2).And.OnlyContain(diagnostic => diagnostic.Id == "YAF6001");
    }

    private static Task<HarnessResult> RunAsync(string source, string assemblyName, HarnessResult? reference = null) =>
        GeneratorHarness.RunAsync(
            source,
            analyzers: [new TransportUseAnalyzer()],
            assemblyName: assemblyName,
            references: reference is null ? null : [MetadataReference.CreateFromImage(reference.Image)]);

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Descriptor.Category} {Text(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
