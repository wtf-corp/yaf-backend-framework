using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Http;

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
        builder.AddYafHttp();
        services(builder.Services);

        _app = builder.Build();
        _app.UseYafHttp();
        map(_app);
        Client = new HttpClient(_handler, disposeHandler: false);
    }

    public HttpClient Client { get; }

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
    }
}
