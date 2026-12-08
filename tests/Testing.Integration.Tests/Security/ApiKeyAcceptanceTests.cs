using System.Net;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The acceptance step of the API key attack suite (15 §5; 09 §3; #1294): only a success accepts a valid key. A 404 from a wrong
// ProtectedPath or a 500 shows nothing about the key, so neither may pass the step, and the message names the status.
public sealed class ApiKeyAcceptanceTests
{
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public void NotFound_IsNotAccepted(HttpStatusCode status)
    {
        var accept = () => ApiKeyAcceptance.Check(status, "/notes/export", "before it was revoked");

        accept.Should().Throw<YafAssertionException>().WithMessage($"*GET /notes/export*got {(int)status}*");
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NoContent)]
    public void Success_IsAccepted(HttpStatusCode status)
    {
        var accept = () => ApiKeyAcceptance.Check(status, "/notes/export", "before it was revoked");

        accept.Should().NotThrow();
    }
}
