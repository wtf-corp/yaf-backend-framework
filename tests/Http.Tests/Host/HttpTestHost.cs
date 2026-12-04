using Http.Tests.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Authorization;
using YAF.Http;
using YAF.Http.Authentication;

// Not Http.Tests.Host: that namespace would hide Microsoft.Extensions.Hosting.Host from the other tests of this project.
namespace Http.Tests;

/// <summary>
/// A YAF HTTP host in the test process, set up with <c>AddYafHttp</c> and <c>UseYafHttp</c>: Kestrel on a loopback port the system picks,
/// and every log of every category and level recorded in <see cref="Logs"/>. A test that adds to the setup, such as authentication, does
/// it in <c>configure</c>, which runs before <c>AddYafHttp</c>.
/// </summary>
/// <remarks>
/// Kestrel and not <c>TestServer</c>: the test host package is not a dependency of this project. The environment is Production and the
/// port settings are empty, so that the variables of the machine that runs the tests change neither the pipeline nor the log.
/// <para>
/// <c>UseYafHttp</c> needs authentication and an <see cref="IPrivilegeSource"/> (<c>09</c> §3). When <c>configure</c> adds no
/// authentication, the host adds it with an <see cref="InProcessIssuer"/> of its own, <see cref="Issuer"/>; when <c>services</c> registers
/// no privilege source, the host registers one that grants nothing.
/// </para>
/// </remarks>
internal sealed class HttpTestHost : IAsyncDisposable
{
    private readonly SocketsHttpHandler _handler = new() { UseProxy = false };
    private readonly WebApplication _app;

    public HttpTestHost(Action<WebApplication> map, Action<IServiceCollection> services, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0")
            .UseSetting(WebHostDefaults.HttpPortsKey, string.Empty)
            .UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(Logs);
        configure?.Invoke(builder);
        if (!builder.Services.Any(static service => service.ServiceType == typeof(ExecutionContextMiddleware)))
        {
            AddAuthentication(builder, Issuer = new InProcessIssuer());
        }

        builder.AddYafHttp();
        services(builder.Services);
        builder.Services.TryAddSingleton<IPrivilegeSource>(new NoGrants());

        _app = builder.Build();
        _app.UseYafHttp();
        map(_app);
        Client = new HttpClient(_handler, disposeHandler: false);
    }

    public HttpClient Client { get; }

    /// <summary>The issuer whose tokens the host accepts when the test added no authentication of its own; otherwise null.</summary>
    public InProcessIssuer? Issuer { get; }

    public RecordingLoggerProvider Logs { get; } = new();

    public IServiceProvider Services => _app.Services;

    public async ValueTask StartAsync()
    {
        await _app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        Client.BaseAddress = new Uri(_app.Urls.Single());
    }

    /// <summary>Stops the host once its requests have finished, so that a test reads every log they wrote.</summary>
    public Task StopAsync() => _app.StopAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        _handler.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
        Issuer?.Dispose();
    }

    private static void AddAuthentication(WebApplicationBuilder builder, InProcessIssuer issuer)
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = issuer.MetadataHandler);
    }
}
