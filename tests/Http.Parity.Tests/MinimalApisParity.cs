using ParityApp;
using ParityApp.MinimalApis;
using YAF.Core.Results;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Http;

namespace Http.Parity.Tests;

// The HTTP parity suite against the parity application on minimal APIs (08 §7 item 1; 15 §6; plan 0038, T46). xUnit runs public classes
// only (xUnit1000), and a public class cannot derive from the suite over the host's internal entry point (CA1515 keeps it internal), so
// each test runs one of the suite's cases on a suite of its own, over a host of its own, as TestAppApiKeyAttacks does. ControllersParity
// runs the same cases on the other host.
[Trait("Category", "Docker")]
public sealed class MinimalApisParity
{
    [Fact]
    public Task Create_Is201WithLocationAndBody() => RunAsync(suite => suite.CreateIs201WithLocationAndBody());

    [Fact]
    public Task Get_Is200() => RunAsync(suite => suite.GetIs200());

    [Fact]
    public Task Delete_Is204() => RunAsync(suite => suite.DeleteIs204());

    [Theory]
    [InlineData(ErrorKind.Unauthenticated)]
    [InlineData(ErrorKind.Forbidden)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    [InlineData(ErrorKind.PreconditionFailed)]
    [InlineData(ErrorKind.RateLimited)]
    [InlineData(ErrorKind.Unavailable)]
    [InlineData(ErrorKind.Failure)]
    public Task EachErrorKind_HasItsStatusAndCode(ErrorKind kind) => RunAsync(suite => suite.EachErrorKindHasItsStatusAndCode(kind));

    [Fact]
    public Task ValidationErrors_NameTheirTargets() => RunAsync(suite => suite.ValidationErrorsNameTheirTargets());

    [Theory]
    [InlineData(ErrorKind.Validation)]
    [InlineData(ErrorKind.Unauthenticated)]
    [InlineData(ErrorKind.Forbidden)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    [InlineData(ErrorKind.PreconditionFailed)]
    [InlineData(ErrorKind.RateLimited)]
    [InlineData(ErrorKind.Unavailable)]
    [InlineData(ErrorKind.Failure)]
    public Task EveryProblem_HasTraceIdAndCode(ErrorKind kind) => RunAsync(suite => suite.EveryProblemHasTraceIdAndCode(kind));

    [Fact]
    public Task MalformedJson_IsMalformedRequest() => RunAsync(suite => suite.MalformedJsonIsMalformedRequest());

    [Fact]
    public Task AnUnknownMember_IsMalformed() => RunAsync(suite => suite.AnUnknownMemberIsMalformed());

    [Fact]
    public Task ADuplicateProperty_IsMalformed() => RunAsync(suite => suite.ADuplicatePropertyIsMalformed());

    [Fact]
    public Task AControlCharacter_IsInvalidCharactersAndNothingIsStored() =>
        RunAsync(suite => suite.AControlCharacterIsInvalidCharactersAndNothingIsStored());

    [Fact]
    public Task LessThanAndAmpersand_AreStoredAndReturnedUnchanged() => RunAsync(suite => suite.LessThanAndAmpersandAreStoredAndReturnedUnchanged());

    [Fact]
    public Task AMergePatch_ChangesOnlyTheGivenMembers() => RunAsync(suite => suite.AMergePatchChangesOnlyTheGivenMembers());

    [Fact]
    public Task NoToken_Is401() => RunAsync(suite => suite.NoTokenIs401());

    [Fact]
    public Task NoTenant_IsRefused() => RunAsync(suite => suite.NoTenantIsRefused());

    [Fact]
    public Task AForeignTenantsItem_Is404() => RunAsync(suite => suite.AForeignTenantsItemIs404());

    [Fact]
    public Task AMissingPermission_Is403AtTheEdgeBeforeBinding() => RunAsync(suite => suite.AMissingPermissionIs403AtTheEdgeBeforeBinding());

    [Fact]
    public Task AnAnonymousRequest_PassesWithoutAToken() => RunAsync(suite => suite.AnAnonymousRequestPassesWithoutAToken());

    [Fact]
    public Task IfMatchWithTheCurrentTag_Replaces() => RunAsync(suite => suite.IfMatchWithTheCurrentTagReplaces());

    [Fact]
    public Task AStaleIfMatch_Is412VersionMismatch() => RunAsync(suite => suite.AStaleIfMatchIs412VersionMismatch());

    [Fact]
    public Task NoIfMatchOnARequiresIfMatchRequest_Is412IfMatchRequired() =>
        RunAsync(suite => suite.NoIfMatchOnARequiresIfMatchRequestIs412IfMatchRequired());

    [Fact]
    public Task IfNoneMatch_Is304() => RunAsync(suite => suite.IfNoneMatchIs304());

    [Fact]
    public Task AReplay_IsTheFirstAnswerByteForByte() => RunAsync(suite => suite.AReplayIsTheFirstAnswerByteForByte());

    [Fact]
    public Task AReplayWithAnotherPayload_Is409KeyReused() => RunAsync(suite => suite.AReplayWithAnotherPayloadIs409KeyReused());

    [Fact]
    public Task AMalformedKey_Is400() => RunAsync(suite => suite.AMalformedKeyIs400());

    [Fact]
    public Task OverTheLimit_Is429WithRetryAfter() => RunAsync(suite => suite.OverTheLimitIs429WithRetryAfter());

    [Fact]
    public Task EveryResponse_HasTheSecurityHeaders() => RunAsync(suite => suite.EveryResponseHasTheSecurityHeaders());

    [Fact]
    public Task CacheControl_WithoutETag_IsNoStore() => RunAsync(suite => suite.CacheControlWithoutETagIsNoStore());

    [Fact]
    public Task CacheControl_WithETag_IsPrivateNoCache() => RunAsync(suite => suite.CacheControlWithETagIsPrivateNoCache());

    [Fact]
    public Task APreflightFromAListedOrigin_IsAllowed() => RunAsync(suite => suite.APreflightFromAListedOriginIsAllowed());

    [Fact]
    public Task APreflightFromAnUnlistedOrigin_GetsNoCorsHeader() => RunAsync(suite => suite.APreflightFromAnUnlistedOriginGetsNoCorsHeader());

    [Fact]
    public Task AnUnknownQueryParameter_Is400() => RunAsync(suite => suite.AnUnknownQueryParameterIs400());

    [Fact]
    public Task AHugePageSize_IsClamped() => RunAsync(suite => suite.AHugePageSizeIsClamped());

    [Fact]
    public Task ACursor_PagesTheListToItsEnd() => RunAsync(suite => suite.ACursorPagesTheListToItsEnd());

    [Fact]
    public Task EveryResponse_CarriesTraceresponse() => RunAsync(suite => suite.EveryResponseCarriesTraceresponse());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var host = new YafWebApplicationFactory<MinimalApisHost, ParityContext>(ParityServices.ConnectionName);
        await host.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(host)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<MinimalApisHost, ParityContext> host) : HttpParity<MinimalApisHost, ParityContext>(host);
}
