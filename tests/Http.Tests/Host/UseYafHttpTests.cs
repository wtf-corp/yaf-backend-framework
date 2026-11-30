using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using YAF.Http;

namespace Http.Tests;

public sealed class UseYafHttpTests
{
    [Fact]
    public void UseYafHttp_ReturnsTheSameBuilder()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var app = new ApplicationBuilder(services);

        var returned = app.UseYafHttp();

        returned.Should().BeSameAs(app);
    }
}
