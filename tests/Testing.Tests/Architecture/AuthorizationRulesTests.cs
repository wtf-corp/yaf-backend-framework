using Testing.Tests.Fixtures;
using YAF.Application;
using YAF.Testing;

namespace Testing.Tests.Architecture;

// Rule 5 of 15 §4, first half, over this assembly: every request type carries exactly one authorization marker (09 §1 S8), except the
// dispatcher's wrapper in YAF.Application (specs/0018-identity-tenancy/plan.md, T22). The tests
// create the requests they name, which also shows CA1812 that the fixtures are used.
[Control("S8")]
public sealed class AuthorizationRulesTests
{
    private const string MarkerRule =
        "a request carries exactly one authorization marker: [RequiresPermission], [UserScoped], [SystemOnly] or [AllowAnonymousRequest].";

    // Reading this assembly takes a while, so the tests share one reading.
    private static readonly Lazy<IReadOnlyList<string>> s_violations =
        new(() => YafArchitectureRules.For(typeof(CountBookingsQuery).Assembly).Violations());

    [Fact]
    public void RequestWithoutAMarker_IsAViolation()
    {
        var request = new CountBookingsQuery();

        var violations = s_violations.Value;

        violations.Should().Contain($"{request.GetType().FullName} has no authorization marker: {MarkerRule}");
    }

    [Fact]
    public void RequestWithTwoMarkers_IsAViolation()
    {
        var request = new CancelBookingCommand(BookingId.New());

        var violations = s_violations.Value;

        violations.Should().Contain($"{request.GetType().FullName} has 2 authorization markers: {MarkerRule}");
    }

    [Fact]
    public void RequestWithOneMarker_Passes()
    {
        var request = new ConfirmBookingCommand(BookingId.New());

        var violations = s_violations.Value;

        violations.Should().NotContain(violation => violation.StartsWith($"{request.GetType().FullName} ", StringComparison.Ordinal));
    }

    [Fact]
    public void InternalRequest_IsChecked()
    {
        var request = new CountBookingsQuery();

        var violations = s_violations.Value;

        request.GetType().IsNotPublic.Should().BeTrue();
        violations.Should().Contain($"{request.GetType().FullName} has no authorization marker: {MarkerRule}");
    }

    [Fact]
    public void InternalWrapperOfYaf_IsNotChecked()
    {
        var violations = YafArchitectureRules.For(typeof(IDispatcher).Assembly).Violations();

        violations.Should().BeEmpty();
    }

    [Fact]
    public void StreamQuery_IsChecked()
    {
        var request = new StreamBookingsQuery();

        var violations = s_violations.Value;

        violations.Should().Contain($"{request.GetType().FullName} has no authorization marker: {MarkerRule}");
    }
}
