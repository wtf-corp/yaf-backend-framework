using Http.Tests.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Http;

namespace Http.Tests;

public sealed class UseYafHttpTests
{
    [Fact]
    public async Task UseYafHttp_ReturnsTheSameBuilder()
    {
        // UseYafHttp needs authentication and a privilege source (09 §3): the in-process issuer's settings and a source that grants nothing.
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        await using var app = builder.Build();

        var returned = app.UseYafHttp();

        returned.Should().BeSameAs(app);
    }
}
