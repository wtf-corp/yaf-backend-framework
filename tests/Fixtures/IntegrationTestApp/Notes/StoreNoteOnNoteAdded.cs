using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// The consumer of the app: runs as its system principal in the tenant of the message and dispatches the system-only StoreNoteCommand.
[Consumer("testapp.store-note")]
internal sealed class StoreNoteOnNoteAdded(IDispatcher dispatcher) : IIntegrationEventHandler<NoteAdded>
{
    public async ValueTask<Result> HandleAsync(NoteAdded e, MessageContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new StoreNoteCommand(e.NoteId), ct).ConfigureAwait(false);
}
