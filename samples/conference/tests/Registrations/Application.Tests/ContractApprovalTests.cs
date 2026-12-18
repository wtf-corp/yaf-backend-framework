using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests;

/// <summary>
/// The integration events Registrations publishes are approved in <c>contracts.approved.txt</c>, a line per member (<c>06</c> §2). A
/// changed or removed line breaks Registrations' consumers: the contract gets a new version beside the old one instead.
/// </summary>
public sealed class ContractApprovalTests
{
    [Fact]
    public void Contracts_MatchTheApprovedFile() =>
        ContractAssert.MatchesApproved([typeof(ReserveSeatRequestedV1).Assembly]);
}
