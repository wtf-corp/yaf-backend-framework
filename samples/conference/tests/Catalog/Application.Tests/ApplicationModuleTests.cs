using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Validation;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

namespace YAF.Samples.Conference.Catalog.Application.Tests;

public sealed class ApplicationModuleTests
{
    [Fact]
    public void AddCatalogApplication_RegistersTheGeneratedHandlers()
    {
        var builder = new FakeHostApplicationBuilder();

        builder.AddCatalogApplication();

        builder.Services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IRequestHandler<CreateSessionCommand, Result<CreateSessionResponse>>)
            && descriptor.ImplementationType == typeof(CreateSessionHandler));
        builder.Services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IValidator<CreateSessionCommand>)
            && descriptor.ImplementationType == typeof(CreateSessionValidator));
    }
}
