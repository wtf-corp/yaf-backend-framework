using System.Reflection;
using Application.Tests.Registration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Errors;
using YAF.Application.Input;
using YAF.Core.Results;

namespace Application.Tests.Errors;

public sealed class ErrorCatalogProviderTests
{
    [Fact]
    public void Errors_ListsTheServicesAndCoreCodes()
    {
        string[] expected = [Listing.Errors.NotFound.Code, ApplicationErrors.ConcurrencyConflict.Code, CoreErrors.Uninitialised.Code];
        using var provider = Build(new ServiceCollection().AddYafApplication(_ => { }));

        var errors = provider.GetRequiredService<IErrorCatalogProvider>().Errors;

        errors.Select(entry => entry.Descriptor.Code).Should().Contain(expected);
    }

    [Fact]
    public void Errors_KeepDeclaringTypes()
    {
        using var provider = Build(new ServiceCollection().AddYafApplication(_ => { }));

        var errors = provider.GetRequiredService<IErrorCatalogProvider>().Errors;

        errors.Should().Contain(new ErrorCatalogEntry(Listing.Errors.NotFound, "Application.Tests.Errors.Listing+Errors"))
            .And.Contain(new ErrorCatalogEntry(ApplicationErrors.ConcurrencyConflict, "YAF.Application.Errors.ApplicationErrors"));
    }

    [Fact]
    public void Errors_AssemblyWithoutAttribute_IsSkipped()
    {
        using var provider = Build(WithSource(typeof(FactAttribute).Assembly));

        var errors = provider.GetRequiredService<IErrorCatalogProvider>().Errors;

        errors.Should().BeEmpty();
    }

    [Fact]
    public void Errors_ReadsOnlyTheSourcesAssemblies()
    {
        using var provider = Build(WithSource(typeof(ApplicationErrors).Assembly));

        var errors = provider.GetRequiredService<IErrorCatalogProvider>().Errors;

        errors.Should().Equal(
            new ErrorCatalogEntry(AuthorizationErrors.Undeclared, "YAF.Application.Authorization.AuthorizationErrors"),
            new ErrorCatalogEntry(AuthorizationErrors.Unauthenticated, "YAF.Application.Authorization.AuthorizationErrors"),
            new ErrorCatalogEntry(AuthorizationErrors.TenantRequired, "YAF.Application.Authorization.AuthorizationErrors"),
            new ErrorCatalogEntry(AuthorizationErrors.Forbidden, "YAF.Application.Authorization.AuthorizationErrors"),
            new ErrorCatalogEntry(AuthorizationErrors.SystemOnly, "YAF.Application.Authorization.AuthorizationErrors"),
            new ErrorCatalogEntry(AuthorizationErrors.SystemActor, "YAF.Application.Authorization.AuthorizationErrors"),
            new ErrorCatalogEntry(AuthorizationErrors.StepUpRequired, "YAF.Application.Authorization.AuthorizationErrors"),
            new ErrorCatalogEntry(ApplicationErrors.ConcurrencyConflict, "YAF.Application.Errors.ApplicationErrors"),
            new ErrorCatalogEntry(ApplicationErrors.DependencyUnavailable, "YAF.Application.Errors.ApplicationErrors"),
            new ErrorCatalogEntry(ApplicationErrors.DomainEventDepthExceeded, "YAF.Application.Errors.ApplicationErrors"),
            new ErrorCatalogEntry(ApplicationErrors.RequestTimeout, "YAF.Application.Errors.ApplicationErrors"),
            new ErrorCatalogEntry(ApplicationErrors.VersionMismatch, "YAF.Application.Errors.ApplicationErrors"),
            new ErrorCatalogEntry(ApplicationErrors.InvalidCursor, "YAF.Application.Errors.ApplicationErrors"),
            new ErrorCatalogEntry(YAF.Application.Idempotency.IdempotencyErrors.KeyReused, "YAF.Application.Idempotency.IdempotencyErrors"),
            new ErrorCatalogEntry(YAF.Application.Idempotency.IdempotencyErrors.InProgress, "YAF.Application.Idempotency.IdempotencyErrors"),
            new ErrorCatalogEntry(YAF.Application.Idempotency.IdempotencyErrors.TenantRequired, "YAF.Application.Idempotency.IdempotencyErrors"),
            new ErrorCatalogEntry(InputErrors.InvalidCharacters, "YAF.Application.Input.InputErrors"),
            new ErrorCatalogEntry(YAF.Application.Jobs.JobErrors.Abandon, "YAF.Application.Jobs.JobErrors"),
            new ErrorCatalogEntry(YAF.Application.Jobs.JobErrors.NotFound, "YAF.Application.Jobs.JobErrors"),
            new ErrorCatalogEntry(YAF.Application.Jobs.JobErrors.NotParked, "YAF.Application.Jobs.JobErrors"),
            new ErrorCatalogEntry(YAF.Application.Jobs.JobErrors.NotOpen, "YAF.Application.Jobs.JobErrors"),
            new ErrorCatalogEntry(YAF.Application.Jobs.JobErrors.DuplicateOpen, "YAF.Application.Jobs.JobErrors"),
            new ErrorCatalogEntry(YAF.Application.Jobs.JobErrors.RetryRequested, "YAF.Application.Jobs.JobErrors"),
            new ErrorCatalogEntry(YAF.Application.Messaging.MessagingErrors.Poison, "YAF.Application.Messaging.MessagingErrors"),
            new ErrorCatalogEntry(YAF.Application.Messaging.OutboxErrors.NotFound, "YAF.Application.Messaging.OutboxErrors"),
            new ErrorCatalogEntry(YAF.Application.Messaging.OutboxErrors.NotParked, "YAF.Application.Messaging.OutboxErrors"));
    }

    [Fact]
    public void Errors_AssemblyOfARegisteredHandlerRegistry_IsRead()
    {
        var registry = new HandBuiltRegistry();
        var services = new ServiceCollection().AddYafApplication(app => app.AddHandlers(registry.GetType().Assembly, registry));
        using var provider = Build(services.Replace(ServiceDescriptor.Singleton<IErrorCatalogAssemblySource>(new FixedAssemblySource())));

        var errors = provider.GetRequiredService<IErrorCatalogProvider>().Errors;

        errors.Should().Contain(new ErrorCatalogEntry(Listing.Errors.NotFound, "Application.Tests.Errors.Listing+Errors"));
    }

    private static ServiceProvider Build(IServiceCollection services) =>
        services.AddLogging().AddMetrics().BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    private static IServiceCollection WithSource(params Assembly[] assemblies) =>
        new ServiceCollection().AddYafApplication(_ => { })
            .Replace(ServiceDescriptor.Singleton<IErrorCatalogAssemblySource>(new FixedAssemblySource(assemblies)));
}
