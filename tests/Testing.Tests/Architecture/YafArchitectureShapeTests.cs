using System.Reflection;
using YAF.Application;
using YAF.Application.Messaging;
using YAF.Application.Pipeline;
using YAF.Application.Validation;
using YAF.Testing;

namespace Testing.Tests.Architecture;

// The shape rules of 15 §4: rule 3 over this assembly, whose misshapen fixtures break it and whose other fixtures keep it, and rule 4 over
// classes that FixtureAssemblies writes.
public sealed class YafArchitectureShapeTests : IDisposable
{
    private const string AggregateRule = "an aggregate root has no public constructor and no public setter.";
    private const string EventRule = "a domain event is a record, named with a past-tense verb, that carries no aggregate type.";
    private const string InternalSealedRule = "handlers, validators, repositories and middleware are internal sealed.";

    // Reading this assembly takes a while, so the tests share one reading.
    private static readonly Lazy<IReadOnlyList<string>> s_violations = new(() => YafArchitectureRules.For(typeof(Turnstile).Assembly).Violations());

    private readonly FixtureAssemblies _fixtures = new();

    public void Dispose() => _fixtures.Dispose();

    [Fact]
    public void PublicAggregateConstructor_IsAViolation()
    {
        var violations = s_violations.Value;

        violations.Should().Contain($"{typeof(Turnstile).FullName} has a public constructor: {AggregateRule}");
    }

    [Fact]
    public void PublicAggregateSetter_IsAViolation()
    {
        var violations = s_violations.Value;

        violations.Should().Contain($"{typeof(Turnstile).FullName}.{nameof(Turnstile.Passes)} has a public setter: {AggregateRule}");
    }

    [Fact]
    public void EventNotPastTense_IsAViolation()
    {
        var violations = s_violations.Value;

        violations.Should().Contain($"{typeof(TurnstileTurning).FullName} is not named with a past-tense verb: {EventRule}");
    }

    [Fact]
    public void EventCarryingTheAggregate_IsAViolation()
    {
        var violations = s_violations.Value;

        violations.Should().Contain($"{typeof(TurnstilePassed).FullName}.{nameof(TurnstilePassed.Turnstile)} has an aggregate type: {EventRule}");
    }

    [Fact]
    public void EventNotARecord_IsAViolation()
    {
        var violations = s_violations.Value;

        violations.Should().Contain($"{typeof(TurnstileLocked).FullName} is not a record: {EventRule}");
    }

    [Theory]
    [InlineData("Testing.Tests.Fixtures.Booking")]
    [InlineData("Testing.Tests.Fixtures.BookingConfirmed")]
    [InlineData("Testing.Tests.Architecture.TurnstileReset")]
    [InlineData("Testing.Tests.Fixtures.InMemoryBookingRepository")]
    public void WellShapedType_IsNoViolation(string type)
    {
        var violations = s_violations.Value;

        violations.Should().NotContain(violation =>
            violation.StartsWith($"{type} ", StringComparison.Ordinal) || violation.StartsWith($"{type}.", StringComparison.Ordinal));
    }

    [Fact]
    public void PublicHandler_IsAViolation()
    {
        var application = _fixtures.WriteClass(
            "Acme.Application", "PublishSessionHandler", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IRequestHandler<,>));

        var violations = YafArchitectureRules.For(application).Violations();

        violations.Should().Equal($"Acme.Application.PublishSessionHandler is public sealed: {InternalSealedRule}");
    }

    [Theory]
    [InlineData("Acme.Application", "ListSessionsHandler", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IStreamQueryHandler<,>), "public sealed")]
    [InlineData("Acme.Application", "SessionPublishedHandler", TypeAttributes.NotPublic, typeof(IDomainEventHandler<>), "internal")]
    [InlineData("Acme.Application", "ReserveSeatOnRegistration", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IIntegrationEventHandler<>), "public sealed")]
    [InlineData("Acme.Application", "PublishSessionValidator", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IValidator<>), "public sealed")]
    [InlineData("Acme.Application", "AuditMiddleware", TypeAttributes.Public, typeof(IRequestMiddleware<,>), "public")]
    [InlineData("Acme.Infrastructure", "SessionRepository", TypeAttributes.Public | TypeAttributes.Sealed, null, "public sealed")]
    public void NotInternalSealed_IsAViolation(string layer, string name, TypeAttributes attributes, Type? contract, string shape)
    {
        var assembly = _fixtures.WriteClass(layer, name, attributes, contract);

        var violations = YafArchitectureRules.For(assembly).Violations();

        violations.Should().Equal($"{layer}.{name} is {shape}: {InternalSealedRule}");
    }

    [Fact]
    public void PublicMiddlewareOutsideYaf_IsAViolation()
    {
        var application = _fixtures.WriteClass(
            "Acme.Application", "AuditMiddleware", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IRequestMiddleware<,>));

        var violations = YafArchitectureRules.For(application).Violations();

        violations.Should().Equal($"Acme.Application.AuditMiddleware is public sealed: {InternalSealedRule}");
    }

    // YAF's own middleware is public, so that an app can name it when it orders its pipeline (04 §3).
    [Fact]
    public void PublicMiddlewareInYaf_IsNoViolation()
    {
        var yaf = _fixtures.WriteClass("YAF.Http", "AuditMiddleware", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IRequestMiddleware<,>));

        var violations = YafArchitectureRules.For(yaf).Violations();

        violations.Should().BeEmpty();
    }

    // Only YAF's own packages are exempt: an app's assembly whose name starts with "YAF." is checked like any other.
    [Fact]
    public void PublicMiddlewareInAppAssemblyNamedYafDot_IsAViolation()
    {
        var application = _fixtures.WriteClass(
            "YAF.Contoso", "AuditMiddleware", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IRequestMiddleware<,>));

        var violations = YafArchitectureRules.For(application).Violations();

        violations.Should().Equal($"YAF.Contoso.AuditMiddleware is public sealed: {InternalSealedRule}");
    }

    [Fact]
    public void PublicHandlerInYaf_IsAViolation()
    {
        var yaf = _fixtures.WriteClass("YAF.Something", "PublishSessionHandler", TypeAttributes.Public | TypeAttributes.Sealed, typeof(IRequestHandler<,>));

        var violations = YafArchitectureRules.For(yaf).Violations();

        violations.Should().Equal($"YAF.Something.PublishSessionHandler is public sealed: {InternalSealedRule}");
    }

    [Fact]
    public void InternalSealedHandler_IsNoViolation()
    {
        var application = _fixtures.WriteClass("Acme.Application", "PublishSessionHandler", TypeAttributes.Sealed, typeof(IRequestHandler<,>));

        var violations = YafArchitectureRules.For(application).Violations();

        violations.Should().BeEmpty();
    }
}
