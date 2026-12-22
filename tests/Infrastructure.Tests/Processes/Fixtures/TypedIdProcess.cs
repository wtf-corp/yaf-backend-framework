using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Processes;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.Events;

namespace Infrastructure.Tests.Processes.Fixtures;

// An id declared in this assembly, beside UserId of YAF.Core (ADR-0048, follow-up 1).
[TypedId]
internal readonly partial record struct BadgeId;

internal sealed record BadgeRequested(UserId User, BadgeId Badge) : DomainEvent;

internal sealed record BadgePrintRequested(UserId User, BadgeId Badge) : DomainEvent;

internal sealed record BadgeExpired(UserId User, BadgeId Badge);

[SystemOnly]
internal sealed record PrintBadge(UserId User, BadgeId Badge) : ICommand<Result>;

// The ids a handled timeout or a dispatched command carried.
internal sealed class SeenBadges
{
    public List<(UserId User, BadgeId Badge)> All { get; } = [];
}

// The process manager of the typed id tests: a request asks for a timeout, a print request sends a command, each with both ids.
internal sealed class TypedIdProcess(SeenBadges seen)
    : ProcessManager<TypedIdProcess.State>, IStartedBy<BadgeRequested>, IStartedBy<BadgePrintRequested>, IHandlesTimeout<BadgeExpired>
{
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    public ValueTask<Result> HandleAsync(BadgeRequested message, IProcessContext context, CancellationToken ct)
    {
        context.RequestTimeout(new BadgeExpired(message.User, message.Badge), Patience);
        return ValueTask.FromResult(Result.Success());
    }

    public ValueTask<Result> HandleAsync(BadgePrintRequested message, IProcessContext context, CancellationToken ct)
    {
        context.Send(new PrintBadge(message.User, message.Badge));
        return ValueTask.FromResult(Result.Success());
    }

    public ValueTask<Result> HandleAsync(BadgeExpired timeout, IProcessContext context, CancellationToken ct)
    {
        seen.All.Add((timeout.User, timeout.Badge));
        return ValueTask.FromResult(Result.Success());
    }

    protected override void Correlate(ICorrelationBuilder c) => c.On<BadgeRequested>(e => e.Badge).On<BadgePrintRequested>(e => e.Badge);

    internal sealed class State : ProcessState;
}

internal sealed class PrintBadgeHandler(SeenBadges seen) : IRequestHandler<PrintBadge, Result>
{
    public ValueTask<Result> HandleAsync(PrintBadge request, CancellationToken ct)
    {
        seen.All.Add((request.User, request.Badge));
        return ValueTask.FromResult(Result.Success());
    }
}
