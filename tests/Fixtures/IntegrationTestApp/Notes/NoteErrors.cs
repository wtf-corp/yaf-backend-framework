using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

internal abstract class NoteErrors : IErrorCatalog
{
    public static readonly ErrorDescriptor NotFound = Error.NotFound("The note was not found.");
}
