using YAF.Application.UnitOfWork;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests;

/// <summary>
/// The catalog's error catalogue is approved in <c>errors.approved.txt</c>: the service's own codes and YAF's <c>core.*</c> codes, which its
/// clients receive too (<c>03</c> §2.1). A changed code is a breaking change.
/// </summary>
public sealed class ErrorCatalogueApprovalTests
{
    [Fact]
    public void ErrorCatalogue_MatchesTheApprovedFile() =>
        ErrorCatalogAssert.MatchesApproved(
        [
            typeof(CoreErrors).Assembly,
            typeof(DomainErrors).Assembly,
            typeof(ApplicationErrors).Assembly,
            typeof(Session).Assembly,
            typeof(CreateSessionCommand).Assembly,
        ]);
}
