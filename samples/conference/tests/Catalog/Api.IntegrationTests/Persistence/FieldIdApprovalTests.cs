using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// Every stored value of a protected member is bound to its field id, so an id that changes or disappears leaves the stored values unreadable
// (05 §6, logical field ids; 05 §11, protection 4). The catalog's ids are approved in fields.approved.txt next to this file. When a memento
// type or a protected member is renamed, pin the recorded id with [FieldId("…")]; never edit or remove a line of the approved file.
public sealed class FieldIdApprovalTests
{
    [Fact]
    public void FieldIds_MatchApproved() =>
        FieldIdAssert.MatchesApproved([typeof(CatalogDbContext).Assembly]);
}
