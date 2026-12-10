using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// Publishes NoteAdded through the outbox, in the transaction of the command's unit of work.
internal sealed class AddNoteHandler(IIntegrationEventPublisher publisher) : IRequestHandler<AddNoteCommand, Result>
{
    public ValueTask<Result> HandleAsync(AddNoteCommand request, CancellationToken ct)
    {
        publisher.Publish(new NoteAdded(request.Id));
        return ValueTask.FromResult(Result.Success());
    }
}
