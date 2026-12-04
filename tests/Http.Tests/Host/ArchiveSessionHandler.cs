using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace Http.Tests;

/// <summary>Fails as a bug or a broken dependency does: with an exception, which the default pipeline rethrows.</summary>
/// <remarks>
/// Only the generated handler registry creates it, through dependency injection, which CA1812 does not see. Its command is nested in it, and
/// creating the command is what shows the analyzer that the handler is used.
/// </remarks>
internal sealed class ArchiveSessionHandler : IRequestHandler<ArchiveSessionHandler.Command, Result>
{
    public ValueTask<Result> HandleAsync(Command request, CancellationToken ct) =>
        throw new InvalidOperationException("Archive store at db-01.internal refused the connection.");

    /// <summary>
    /// The command an endpoint of <see cref="ExceptionHandlerTests"/> sends, as the user its host gives every request, so that the handler's
    /// exception, not the authorization step, decides the response.
    /// </summary>
    [UserScoped]
    internal sealed record Command : ICommand<Result>;
}
