using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Testing.Integration.Auth;

namespace Testing.Integration.Tests.Auth;

// No host and no container: the grants of the test host's users on their own (15 §3.2).
public sealed class TestAuthUnitTests
{
    private readonly TestAuth _auth = new();

    [Fact]
    public async Task With_GrantsInTheTenantOnly()
    {
        var user = UserId.New();
        var (granted, other) = (TenantId.New(), TenantId.New());
        var view = Sessions()["view"];

        _auth.User(user).InTenant(granted).With(view);

        (await LookUpAsync(user, granted).ConfigureAwait(true)).Should().Equal(new PermissionGrant("sessions", "view"));
        (await LookUpAsync(user, other).ConfigureAwait(true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Revoke_TakesThePermissionAway()
    {
        var user = UserId.New();
        var tenant = TenantId.New();
        var sessions = Sessions();
        var granted = _auth.User(user).InTenant(tenant).With(sessions.All);

        granted.Revoke(sessions["view"]);

        (await LookUpAsync(user, tenant).ConfigureAwait(true)).Should().Equal(new PermissionGrant("sessions", "manage"));
    }

    [Fact]
    public async Task Failing_MakesLookupsThrow()
    {
        _auth.Privileges.Failing = true;

        var lookup = () => LookUpAsync(UserId.New(), TenantId.New());

        await lookup.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true);
    }

    [Fact]
    public async Task Lookups_CountsTheCalls()
    {
        var user = UserId.New();
        var tenant = TenantId.New();

        await LookUpAsync(user, tenant).ConfigureAwait(true);
        await LookUpAsync(user, tenant).ConfigureAwait(true);

        _auth.Privileges.Lookups.Should().Be(2);
    }

    private static Feature Sessions() => Feature.Define("sessions", Permission.Define("view"), Permission.Define("manage"));

    private async Task<IReadOnlySet<PermissionGrant>> LookUpAsync(UserId user, TenantId tenant) =>
        await _auth.Privileges.GetPermissionsAsync(Principal.User(user), tenant, CancellationToken.None).ConfigureAwait(true);
}
