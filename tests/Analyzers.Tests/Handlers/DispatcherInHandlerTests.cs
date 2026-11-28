using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Handlers;

namespace Analyzers.Tests.Handlers;

public sealed class DispatcherInHandlerTests
{
    private const string Usings = """
        using System.Threading;
        using System.Threading.Tasks;
        using YAF.Application;
        using YAF.Core.Results;
        using YAF.Domain.Events;

        """;

    [Fact]
    public async Task RequestHandlerTakesDispatcher_ReportsYAF4002()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Close : ICommand<Result>;
            public sealed record Archive : ICommand<Result>;
            internal sealed class CloseHandler(IDispatcher dispatcher) : IRequestHandler<Close, Result>
            {
                public ValueTask<Result> HandleAsync(Close request, CancellationToken ct) => dispatcher.SendAsync(new Archive(), ct);
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF4002");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should().Be("The handler 'Probe.CloseHandler' takes IDispatcher through 'dispatcher'");
        Text(diagnostic).Should().Be("dispatcher");
    }

    [Fact]
    public async Task DomainEventHandlerTakesDispatcher_ReportsYAF4002()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record SessionOpened : DomainEvent;
            internal sealed class NotifySpeakers : IDomainEventHandler<SessionOpened>
            {
                private readonly IDispatcher _dispatcher;
                public NotifySpeakers(IDispatcher dispatcher) => _dispatcher = dispatcher;
                public IDispatcher? Next { get; init; }
                public ValueTask<Result> HandleAsync(SessionOpened domainEvent, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().HaveCount(3).And.OnlyContain(diagnostic => diagnostic.Id == "YAF4002");
        result.Diagnostics.Select(Text).Should().BeEquivalentTo("_dispatcher", "dispatcher", "Next");
    }

    [Fact]
    public async Task EndpointTakesDispatcher_ReportsNothing()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Close : ICommand<Result>;
            public sealed class SessionEndpoints(IDispatcher dispatcher)
            {
                public ValueTask<Result> CloseAsync(CancellationToken ct) => dispatcher.SendAsync(new Close(), ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(source, analyzers: [new DispatcherInHandlerAnalyzer()]);

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
