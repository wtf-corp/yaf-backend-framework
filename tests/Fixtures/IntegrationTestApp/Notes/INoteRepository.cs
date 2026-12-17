namespace IntegrationTestApp.Notes;

internal interface INoteRepository
{
    ValueTask<Note?> FindAsync(NoteId id, CancellationToken ct);

    ValueTask UpdateAsync(Note note, CancellationToken ct);
}
