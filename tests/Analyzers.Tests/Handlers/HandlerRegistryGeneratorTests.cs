using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using YAF.Analyzers.Handlers;
using YAF.Application;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Application.Validation;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.Events;

namespace Analyzers.Tests.Handlers;

public sealed class HandlerRegistryGeneratorTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using YAF.Application;
        using YAF.Core.Results;

        """;

    private const string MessagingUsings = Usings + """
        using YAF.Application.Messaging;
        using YAF.Core.Messaging;

        """;

    [Fact]
    public async Task Handler_EmitsRegistryThatDispatchesItsRequest()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Ping(string Name) : IQuery<Result<string>>;
            public sealed class PingHandler : IRequestHandler<Ping, Result<string>>
            {
                public ValueTask<Result<string>> HandleAsync(Ping request, CancellationToken ct) =>
                    ValueTask.FromResult(Result.Success("pong " + request.Name));
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, runner) = Registered(result);
        var ping = Type(result, "Probe.Ping");
        registry.GetType().IsPublic.Should().BeFalse();
        registry.GetType().Name.Should().EndWith("YafHandlerRegistry");
        registry.DeclaredRequests.Should().Equal(ping);
        registry.HandledRequests.Should().Equal(ping);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IRequestHandler<,>).MakeGenericType(ping, typeof(Result<string>))
            && descriptor.ImplementationType == Type(result, "Probe.PingHandler") && descriptor.Lifetime == ServiceLifetime.Scoped);

        var request = (IRequest<Result<string>>)Activator.CreateInstance(ping, "Ada")!;
        registry.TrySend(request, runner, TestContext.Current.CancellationToken, out var running).Should().BeTrue();
        (await running.ConfigureAwait(true)).Value.Should().Be("pong Ada");
        runner.Calls.Should().Equal("send Probe.Ping");
        registry.TrySend(new Unknown(), runner, TestContext.Current.CancellationToken, out _).Should().BeFalse();
    }

    [Fact]
    public async Task InternalHandler_IsRegistered()
    {
        const string source = Usings + """
            namespace Probe;
            internal sealed record Close : ICommand<Result>;
            internal static class Sessions
            {
                internal sealed class CloseHandler : IRequestHandler<Close, Result>
                {
                    public ValueTask<Result> HandleAsync(Close request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, runner) = Registered(result);
        var close = Type(result, "Probe.Close");
        registry.HandledRequests.Should().Equal(close);
        services.Should().ContainSingle(descriptor => descriptor.ImplementationType == Type(result, "Probe.Sessions+CloseHandler")
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        registry.TrySend((IRequest<Result>)Activator.CreateInstance(close)!, runner, TestContext.Current.CancellationToken, out var running).Should().BeTrue();
        (await running.ConfigureAwait(true)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task StreamHandler_IsDispatched()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Count(int To) : IStreamQuery<int>;
            internal sealed class CountHandler : IStreamQueryHandler<Count, int>
            {
                public async IAsyncEnumerable<int> HandleAsync(Count query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
                {
                    for (var i = 1; i <= query.To; i++)
                    {
                        await Task.Yield();
                        yield return i;
                    }
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, _, runner) = Registered(result);
        var count = Type(result, "Probe.Count");
        registry.DeclaredRequests.Should().Equal(count);
        registry.HandledRequests.Should().Equal(count);
        var query = (IStreamQuery<int>)Activator.CreateInstance(count, 3)!;
        registry.TryStream(query, runner, TestContext.Current.CancellationToken, out var items).Should().BeTrue();
        (await items.ToListAsync(TestContext.Current.CancellationToken).ConfigureAwait(true)).Should().Equal(1, 2, 3);
        runner.Calls.Should().Equal("stream Probe.Count");
        registry.TryStream(new Unknown(), runner, TestContext.Current.CancellationToken, out _).Should().BeFalse();
    }

    [Fact]
    public async Task DomainEventHandler_IsPublished()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record SessionOpened : YAF.Domain.Events.DomainEvent;
            internal sealed class NotifySpeakers : IDomainEventHandler<SessionOpened>
            {
                public ValueTask<Result> HandleAsync(SessionOpened domainEvent, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            internal sealed class UpdateAgenda : IDomainEventHandler<SessionOpened>
            {
                public ValueTask<Result> HandleAsync(SessionOpened domainEvent, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, _, runner) = Registered(result);
        var opened = (IDomainEvent)Activator.CreateInstance(Type(result, "Probe.SessionOpened"))!;
        registry.TryPublish(opened, runner, TestContext.Current.CancellationToken, out var running).Should().BeTrue();
        (await running.ConfigureAwait(true)).IsSuccess.Should().BeTrue();
        runner.Calls.Should().Equal("publish Probe.SessionOpened", "handled by NotifySpeakers", "handled by UpdateAgenda");
        registry.TryPublish(new Unpublished(), runner, TestContext.Current.CancellationToken, out _).Should().BeFalse();
        registry.DeclaredRequests.Should().BeEmpty();
        registry.HandledRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task IntegrationEventHandler_IsRegisteredScopedAndListedWithItsConsumer()
    {
        const string source = MessagingUsings + """
            namespace Probe;
            [IntegrationEvent("catalog.session-published", 1)]
            public sealed record SessionPublished(string Title) : IIntegrationEvent;
            [Consumer("registrations.track-session")]
            internal sealed class TrackSession : IIntegrationEventHandler<SessionPublished>
            {
                public ValueTask<Result> HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, _) = Registered(result);
        var handler = Type(result, "Probe.TrackSession");
        var registration = registry.IntegrationEventHandlers.Should().ContainSingle().Subject;
        registration.EventType.Should().Be(Type(result, "Probe.SessionPublished"));
        registration.HandlerType.Should().Be(handler);
        registration.Consumer.Should().Be("registrations.track-session");
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == handler && descriptor.ImplementationType == handler
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        registry.DeclaredRequests.Should().BeEmpty();
        registry.HandledRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task HandlerWithoutConsumerAttribute_IsListedUnderItsTypeName()
    {
        const string source = MessagingUsings + """
            namespace Probe;
            [IntegrationEvent("catalog.session-published", 1)]
            public sealed record SessionPublished(string Title) : IIntegrationEvent;
            internal static class Tracking
            {
                internal sealed class TrackSession : IIntegrationEventHandler<SessionPublished>
                {
                    public ValueTask<Result> HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, _, _) = Registered(result);
        registry.IntegrationEventHandlers.Should().ContainSingle().Which.Consumer.Should().Be("TrackSession");
    }

    [Fact]
    public async Task TwoHandlersOfOneEvent_AreBothListed()
    {
        const string source = MessagingUsings + """
            namespace Probe;
            [IntegrationEvent("catalog.session-published", 1)]
            public sealed record SessionPublished(string Title) : IIntegrationEvent;
            [Consumer("registrations.track-session")]
            internal sealed class TrackSession : IIntegrationEventHandler<SessionPublished>
            {
                public ValueTask<Result> HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            [Consumer("registrations.notify-attendees")]
            internal sealed class NotifyAttendees : IIntegrationEventHandler<SessionPublished>
            {
                public ValueTask<Result> HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, _) = Registered(result);
        var published = Type(result, "Probe.SessionPublished");
        registry.IntegrationEventHandlers.Select(registration => (registration.EventType, registration.HandlerType, registration.Consumer))
            .Should().BeEquivalentTo([
                (published, Type(result, "Probe.TrackSession"), "registrations.track-session"),
                (published, Type(result, "Probe.NotifyAttendees"), "registrations.notify-attendees"),
            ]);
        services.Select(descriptor => descriptor.ServiceType).Should().BeEquivalentTo([Type(result, "Probe.TrackSession"), Type(result, "Probe.NotifyAttendees")]);
    }

    [Fact]
    public async Task HandlerOfTwoEvents_IsListedTwice()
    {
        const string source = MessagingUsings + """
            namespace Probe;
            [IntegrationEvent("catalog.session-published", 1)]
            public sealed record SessionPublished(string Title) : IIntegrationEvent;
            [IntegrationEvent("catalog.session-cancelled", 1)]
            public sealed record SessionCancelled(string Title) : IIntegrationEvent;
            [Consumer("registrations.track-session")]
            internal sealed class TrackSession : IIntegrationEventHandler<SessionPublished>, IIntegrationEventHandler<SessionCancelled>
            {
                public ValueTask<Result> HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                public ValueTask<Result> HandleAsync(SessionCancelled e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, _) = Registered(result);
        var handler = Type(result, "Probe.TrackSession");
        registry.IntegrationEventHandlers.Select(registration => (registration.EventType, registration.HandlerType, registration.Consumer))
            .Should().BeEquivalentTo([
                (Type(result, "Probe.SessionPublished"), handler, "registrations.track-session"),
                (Type(result, "Probe.SessionCancelled"), handler, "registrations.track-session"),
            ]);
        services.Should().ContainSingle().Which.ServiceType.Should().Be(handler);
    }

    [Fact]
    public async Task Invoker_CallsTheHandlerWithoutReflection()
    {
        // Explicit implementations: a lookup of a public HandleAsync by name would find none.
        const string source = MessagingUsings + """
            namespace Probe;
            [IntegrationEvent("catalog.session-published", 1)]
            public sealed record SessionPublished(string Title) : IIntegrationEvent;
            [IntegrationEvent("catalog.session-cancelled", 1)]
            public sealed record SessionCancelled(string Title) : IIntegrationEvent;
            public sealed class Seen : List<string>;
            internal sealed class TrackSession(Seen seen) : IIntegrationEventHandler<SessionPublished>, IIntegrationEventHandler<SessionCancelled>
            {
                ValueTask<Result> IIntegrationEventHandler<SessionPublished>.HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct)
                {
                    seen.Add($"published {e.Title} as {context.Consumer}");
                    return ValueTask.FromResult(Result.Success());
                }

                ValueTask<Result> IIntegrationEventHandler<SessionCancelled>.HandleAsync(SessionCancelled e, MessageContext context, CancellationToken ct)
                {
                    seen.Add($"cancelled {e.Title} as {context.Consumer}");
                    return ValueTask.FromResult(Result.Success());
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, _) = Registered(result);
        var seen = (List<string>)Activator.CreateInstance(Type(result, "Probe.Seen"))!;
        services.AddSingleton(Type(result, "Probe.Seen"), seen);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        foreach (var registration in registry.IntegrationEventHandlers)
        {
            var title = registration.EventType.Name == "SessionPublished" ? "Keynote" : "Workshop";
            var integrationEvent = Activator.CreateInstance(registration.EventType, title)!;
            var context = new MessageContext(MessageId.New(), "probe.v1", registration.Consumer, 1, DateTimeOffset.UnixEpoch, null);
            (await registration.InvokeAsync(scope.ServiceProvider, integrationEvent, context, TestContext.Current.CancellationToken).ConfigureAwait(true))
                .IsSuccess.Should().BeTrue();
        }

        seen.Should().BeEquivalentTo("published Keynote as TrackSession", "cancelled Workshop as TrackSession");
    }

    [Fact]
    public async Task IntegrationEventHandlerTheRegistryCannotRegister_RegistrationThrowsNamingIt()
    {
        const string source = MessagingUsings + """
            namespace Probe;
            [IntegrationEvent("catalog.session-published", 1)]
            public sealed record SessionPublished(string Title) : IIntegrationEvent;
            internal static class Tracking
            {
                private sealed class TrackSession : IIntegrationEventHandler<SessionPublished>
                {
                    public ValueTask<Result> HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
            }
            internal struct NotifyAttendees : IIntegrationEventHandler<SessionPublished>
            {
                public ValueTask<Result> HandleAsync(SessionPublished e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Registering(result).Should().Throw<InvalidOperationException>().WithMessage("*Probe.Tracking.TrackSession*Probe.NotifyAttendees*");
    }

    [Fact]
    public async Task Validator_IsRegistered()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Rename(string Title) : ICommand<Result>;
            internal sealed class RenameValidator : YAF.Application.Validation.Validator<Rename>;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (_, services, _) = Registered(result);
        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IValidator<>).MakeGenericType(Type(result, "Probe.Rename"))
            && descriptor.ImplementationType == Type(result, "Probe.RenameValidator") && descriptor.Lifetime == ServiceLifetime.Scoped);
    }

    [Fact]
    public async Task ValidatorTheRegistryCannotName_RegisterThrowsNamingIt()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Rename(string Title) : ICommand<Result>;
            internal sealed class RenameHandler : IRequestHandler<Rename, Result>
            {
                public ValueTask<Result> HandleAsync(Rename request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            internal static class Rules
            {
                private sealed class RenameValidator : YAF.Application.Validation.Validator<Rename>;
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var attribute = result.Assembly!.GetCustomAttribute<YafHandlersAttribute>()!;
        var registry = (IHandlerRegistry)Activator.CreateInstance(attribute.Registry)!;
        var register = () => registry.Register(new ServiceCollection());
        register.Should().Throw<InvalidOperationException>().WithMessage("*Probe.Rules.RenameValidator*");
    }

    [Fact]
    public async Task UnnameableEventHandler_RegistrationThrowsNamingIt()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record SessionOpened : YAF.Domain.Events.DomainEvent;
            internal static class Notifications
            {
                private sealed class NotifySpeakers : IDomainEventHandler<SessionOpened>
                {
                    public ValueTask<Result> HandleAsync(SessionOpened domainEvent, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var register = Registering(result);
        register.Should().Throw<InvalidOperationException>().WithMessage("*Probe.Notifications.NotifySpeakers*");
    }

    [Fact]
    public async Task StructHandler_RegistrationThrowsNamingIt()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Open : ICommand<Result>;
            internal struct OpenHandler : IRequestHandler<Open, Result>
            {
                public ValueTask<Result> HandleAsync(Open request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var register = Registering(result);
        register.Should().Throw<InvalidOperationException>().WithMessage("*Probe.OpenHandler*");
    }

    [Fact]
    public async Task HandlerOfInaccessibleType_IsLeftOut()
    {
        const string source = Usings + """
            using YAF.Application.Validation;
            namespace Probe;
            public sealed record Open : ICommand<Result>;
            public sealed record Venue(string Name);
            internal sealed class OpenHandler : IRequestHandler<Open, Result>
            {
                public ValueTask<Result> HandleAsync(Open request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            internal static class Hidden
            {
                private sealed class VenueValidator : Validator<Venue>;
                private sealed record Close : ICommand<Result>;
                private sealed record Count : IStreamQuery<int>;
                private sealed record Closed : YAF.Domain.Events.DomainEvent;
                internal sealed class CloseHandler : IRequestHandler<Close, Result>, IValidator<Close>
                {
                    ValueTask<Result> IRequestHandler<Close, Result>.HandleAsync(Close request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                    ValueTask<Result> IValidator<Close>.ValidateAsync(Close instance, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
                internal sealed class CountHandler : IStreamQueryHandler<Count, int>
                {
                    IAsyncEnumerable<int> IStreamQueryHandler<Count, int>.HandleAsync(Count query, CancellationToken ct) => System.Linq.AsyncEnumerable.Empty<int>();
                }
                internal sealed class NotifyClosed : IDomainEventHandler<Closed>
                {
                    ValueTask<Result> IDomainEventHandler<Closed>.HandleAsync(Closed domainEvent, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, _) = Registered(result);
        var open = Type(result, "Probe.Open");
        registry.DeclaredRequests.Should().Equal(open);
        registry.HandledRequests.Should().Equal(open);
        services.Should().ContainSingle().Which.ImplementationType.Should().Be(Type(result, "Probe.OpenHandler"));
    }

    [Fact]
    public async Task DeclaredRequestWithoutHandler_IsListed()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Open : ICommand<Result>;
            public sealed record List : IStreamQuery<string>;
            public abstract record Base : IQuery<Result>;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var (registry, services, _) = Registered(result);
        registry.DeclaredRequests.Should().Equal(Type(result, "Probe.Open"), Type(result, "Probe.List"));
        registry.HandledRequests.Should().BeEmpty();
        services.Should().BeEmpty();
    }

    [Fact]
    public async Task NoHandlerOrRequest_EmitsNothing()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed class Plain;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        result.Assembly!.GetCustomAttribute<YafHandlersAttribute>().Should().BeNull();
    }

    [Fact]
    public async Task FriendAssemblyWithHandlers_BuildsWithoutClash()
    {
        const string first = Usings + """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Second")]
            namespace First;
            public sealed record Open : ICommand<Result>;
            internal sealed class OpenHandler : IRequestHandler<Open, Result>
            {
                public ValueTask<Result> HandleAsync(Open request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;
        const string second = Usings + """
            namespace Second;
            public sealed record Close : ICommand<Result>;
            internal sealed class CloseHandler : IRequestHandler<Close, Result>
            {
                public ValueTask<Result> HandleAsync(Close request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var firstResult = await RunAsync(first, "First");
        using var secondResult = await RunAsync(second, "Second", [MetadataReference.CreateFromImage(firstResult.Image)]);

        firstResult.Diagnostics.Should().BeEmpty();
        secondResult.Diagnostics.Should().BeEmpty();
        Registered(firstResult).Registry.HandledRequests.Should().Equal(Type(firstResult, "First.Open"));
        Registered(secondResult).Registry.HandledRequests.Should().Equal(Type(secondResult, "Second.Close"));
    }

    private static Task<HarnessResult> RunAsync(string source, string assemblyName = "Snippet", IEnumerable<MetadataReference>? references = null) =>
        GeneratorHarness.RunAsync(source, [new HandlerRegistryGenerator()], assemblyName: assemblyName, references: references);

    private static Type Type(HarnessResult result, string name) => result.Assembly!.GetType(name, throwOnError: true)!;

    /// <summary>A call of <c>Register</c> on the registry the assembly's attribute names.</summary>
    private static Action Registering(HarnessResult result)
    {
        var attribute = result.Assembly!.GetCustomAttribute<YafHandlersAttribute>();
        attribute.Should().NotBeNull("the generator emits [assembly: YafHandlers(...)]");
        var registry = (IHandlerRegistry)Activator.CreateInstance(attribute!.Registry)!;
        return () => registry.Register(new ServiceCollection());
    }

    /// <summary>The registry the assembly's attribute names, the services it registered, and a runner over them.</summary>
    private static (IHandlerRegistry Registry, IServiceCollection Services, RecordingRunner Runner) Registered(HarnessResult result)
    {
        var attribute = result.Assembly!.GetCustomAttribute<YafHandlersAttribute>();
        attribute.Should().NotBeNull("the generator emits [assembly: YafHandlers(...)]");
        var registry = (IHandlerRegistry)Activator.CreateInstance(attribute!.Registry)!;
        var services = new ServiceCollection();
        registry.Register(services);
        return (registry, services, new RecordingRunner(services));
    }

    private sealed record Unknown : IQuery<Result<string>>, IStreamQuery<int>;

    private sealed record Unpublished : DomainEvent;
}
