using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Pipeline;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests;

public sealed class PipelineApprovalTests
{
    [Fact]
    public void Pipeline_MatchesTheApprovedFile()
    {
        var builder = new FakeHostApplicationBuilder();
        builder.AddRegistrationsApplication();

        // The test project has the abstractions only, no container; the descriptor's factory reads nothing from the provider.
        var registration = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IPipelineDescriptor));
        var text = ((IPipelineDescriptor)registration.ImplementationFactory!(null!)).Render();

        Approvals.Verify(text, "pipeline");
    }
}
