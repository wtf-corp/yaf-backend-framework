using System.Reflection;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace Application.Tests.Authorization;

public sealed class AuthorizationErrorsTests
{
    [Fact]
    public void Codes_AreTheDeclaredOnes()
    {
        var codes = typeof(AuthorizationErrors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => ((ErrorDescriptor)field.GetValue(null)!).Code);

        codes.Should().BeEquivalentTo(
            "core.authorization.undeclared",
            "core.authorization.unauthenticated",
            "core.authorization.tenant_required",
            "core.authorization.forbidden",
            "core.authorization.system_only",
            "core.authorization.system_actor",
            "core.authorization.step_up_required");
    }

    [Fact]
    public void Kinds_MapToTheDeclaredStatus()
    {
        AuthorizationErrors.Undeclared.Kind.Should().Be(ErrorKind.Forbidden);
        AuthorizationErrors.Unauthenticated.Kind.Should().Be(ErrorKind.Unauthenticated);
        AuthorizationErrors.TenantRequired.Kind.Should().Be(ErrorKind.Validation);
        AuthorizationErrors.Forbidden.Kind.Should().Be(ErrorKind.Forbidden);
        AuthorizationErrors.SystemOnly.Kind.Should().Be(ErrorKind.Forbidden);
        AuthorizationErrors.SystemActor.Kind.Should().Be(ErrorKind.Forbidden);
        AuthorizationErrors.StepUpRequired.Kind.Should().Be(ErrorKind.Unauthenticated);
    }

    [Fact]
    public void ResourceAuthorizer_IsContravariant()
    {
        var parameter = typeof(IResourceAuthorizer<>).GetGenericArguments().Single();

        parameter.GenericParameterAttributes.Should().HaveFlag(GenericParameterAttributes.Contravariant);
        typeof(IResourceAuthorizer<object>).Should().BeAssignableTo<IResourceAuthorizer<string>>();
    }
}
