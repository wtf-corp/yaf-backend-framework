using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests;

/// <summary>
/// The integration events Catalog publishes are approved in <c>contracts.approved.txt</c>, a line per member (<c>06</c> §2). A changed or
/// removed line breaks Catalog's consumers: the contract gets a new version beside the old one instead.
/// </summary>
public sealed class ContractApprovalTests
{
    [Fact]
    public void Contracts_MatchTheApprovedFile() =>
        ContractAssert.MatchesApproved([typeof(SessionPublishedV1).Assembly]);
}
