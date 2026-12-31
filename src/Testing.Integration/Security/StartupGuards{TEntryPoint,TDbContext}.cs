using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Http.Cors;
using YAF.Persistence.EfCore;
using Xunit;
using Xunit.v3;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The startup guard suite (<c>15</c> §5; <c>09</c> §1 S3, §9): the app refuses to start in Production with each unsafe option on, and
/// with each required extension point missing, and names what is wrong.
/// </summary>
/// <remarks>
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}"/> refuses Production, so each test starts the app of
/// <typeparamref name="TEntryPoint"/> in a plain <see cref="WebApplicationFactory{TEntryPoint}"/> of its own, in Production, with the
/// app's own services and no test double. Each host gets a generated <c>Redaction:Hmac:Key</c>, a generated current key for the ring of
/// every purpose of <see cref="KeyPurposes.All"/>, and, unless the test removes it, an
/// <see cref="IPrivilegeSource"/> that grants nothing when the app registers none, so that it gets past <c>UseYafHttp</c> to the startup
/// checks. The unsafe options are the keys of the app's <see cref="UnsafeOptionsRegistry"/>. A test asserts the failure that names the key
/// or the extension point: an <see cref="OptionsValidationException"/>, or an <see cref="AggregateException"/> holding one, for an unsafe
/// option; the <see cref="InvalidOperationException"/> of <c>UseYafHttp</c> for an extension point. Other failures of an unconfigured
/// Production host, such as a missing connection string, do not count. No host gets a database: each fails before it would connect.
/// <see cref="CorsAnyOriginInProductionFailsNamingIt"/> needs CORS (<c>AddCors()</c> of <c>AddYafHttp</c>); in a host without it, one with no
/// <see cref="YafCorsOptions"/> among its services, the test is reported as skipped with that reason. When the start
/// fails before the app's services can be read, nothing tells whether it has CORS, and the test fails with that outcome.
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogStartupGuards : StartupGuards&lt;Program, CatalogDbContext&gt;;
/// </code>
/// </example>
public abstract class StartupGuards<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    /// <summary>With each unsafe option on alone, and not acknowledged, the start fails with a failure that names its key.</summary>
    [Fact]
    public void EachUnsafeOptionOnFailsNamingIt()
    {
        foreach (var key in UnsafeOptions())
        {
            var thrown = Start([KeyValuePair.Create<string, string?>(key, "true")], privilegeSource: true);

            if (!Failures(thrown).Any(failure => Names(failure, key)))
            {
                throw Failure(
                    $"Expected the start in Production with the unsafe option {key} on to fail naming it, but {Outcome(thrown)}.", thrown);
            }
        }
    }

    /// <summary>Without an <see cref="IPrivilegeSource"/>, <c>UseYafHttp</c> refuses the start and names it.</summary>
    [Fact]
    public void EachRequiredExtensionPointMissingFailsNamingIt()
    {
        var thrown = Start([], privilegeSource: false);

        if (thrown is not InvalidOperationException || !Names(thrown.Message, nameof(IPrivilegeSource)))
        {
            throw Failure(
                $"Expected the start in Production without an {nameof(IPrivilegeSource)} to fail naming it, but {Outcome(thrown)}.", thrown);
        }
    }

    /// <summary>With every unsafe option on and listed in <c>Security:AcknowledgedUnsafe</c>, the startup checks run and none of their failures
    /// names an unsafe option.</summary>
    [Fact]
    public void AcknowledgedUnsafeOptionsFailNothingNamingThem()
    {
        var keys = UnsafeOptions();
        var thrown = Start(
            [
                .. keys.Select(key => KeyValuePair.Create<string, string?>(key, "true")),
                .. keys.Select((key, i) => KeyValuePair.Create<string, string?>(
                    string.Create(CultureInfo.InvariantCulture, $"Security:AcknowledgedUnsafe:{i}"), key)),
            ],
            privilegeSource: true);

        if (thrown is not null && !Failures(thrown).Any())
        {
            throw Failure($"Expected the startup checks to run, but {Outcome(thrown)}.", thrown);
        }

        var named = keys.Where(key => Failures(thrown).Any(failure => Names(failure, key))).ToList();
        if (named.Count > 0)
        {
            throw Failure(
                $"Expected no failure to name an acknowledged unsafe option, but one names {string.Join(", ", named)}.", thrown);
        }
    }

    /// <summary>With <c>*</c> in <c>Cors:AllowedOrigins</c>, the start in Production fails with a failure that names the key (<c>08</c> §7
    /// item 6). Skipped in a host that registers no CORS; fails when the app's services were never read.</summary>
    [Fact]
    public void CorsAnyOriginInProductionFailsNamingIt()
    {
        const string key = "Cors:AllowedOrigins";
        using var app = new ProductionApp([KeyValuePair.Create<string, string?>($"{key}:0", "*")], privilegeSource: true);
        var thrown = Run(app);

        if (app.CorsRegistered is not { } corsRegistered)
        {
            throw Failure($"Expected to read the app's services to see whether it registers CORS, but {Outcome(thrown)} before that.", thrown);
        }

        if (!corsRegistered)
        {
            // xUnit v3's dynamic skip contract, as ApiKeyAttacks uses it: this package references no assertion library.
            throw new InvalidOperationException(
                $"{DynamicSkipToken.Value}The app registers no CORS (no {nameof(YafCorsOptions)} among its services), so * cannot be configured.");
        }

        if (!Failures(thrown).Any(failure => Names(failure, key)))
        {
            throw Failure($"Expected the start in Production with * in {key} to fail naming it, but {Outcome(thrown)}.", thrown);
        }
    }

    // The keys of the app's unsafe options, read from a host that UseYafHttp then refuses before anything starts.
    private static List<string> UnsafeOptions()
    {
        using var app = new ProductionApp([], privilegeSource: false);
        var thrown = Run(app);
        return app.UnsafeOptions is { Count: > 0 } keys
            ? keys
            : throw Failure("Expected the app to register at least one unsafe option, but found none.", thrown);
    }

    private static Exception? Start(IEnumerable<KeyValuePair<string, string?>> settings, bool privilegeSource)
    {
        using var app = new ProductionApp(settings, privilegeSource);
        return Run(app);
    }

    private static Exception? Run(ProductionApp app)
    {
        try
        {
            _ = app.Services;
            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return exception;
        }
    }

    private static IEnumerable<string> Failures(Exception? thrown) => thrown switch
    {
        OptionsValidationException validation => validation.Failures,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions.OfType<OptionsValidationException>().SelectMany(e => e.Failures),
        _ => [],
    };

    private static bool Names(string text, string name) => text.Contains(name, StringComparison.OrdinalIgnoreCase);

    private static string Outcome(Exception? thrown) => thrown is null ? "it started" : $"it threw {thrown.GetType().Name}";

    private static YafAssertionException Failure(string message, Exception? thrown) =>
        thrown is null ? new YafAssertionException(message) : new YafAssertionException(message, thrown);

    // The app in Production, with a generated redaction key and a generated key for every ring, and with the stand-in privilege source or
    // without any.
    private sealed class ProductionApp(IEnumerable<KeyValuePair<string, string?>> settings, bool privilegeSource) : WebApplicationFactory<TEntryPoint>
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string>? UnsafeOptions { get; private set; }

        // Null until the app's services are read: a start that fails before that says nothing about CORS.
        public bool? CorsRegistered { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseContentRoot(Path.GetDirectoryName(typeof(TEntryPoint).Assembly.Location)!);
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            [
                KeyValuePair.Create<string, string?>("Redaction:Hmac:KeyId", "1"),
                KeyValuePair.Create<string, string?>("Redaction:Hmac:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
                .. KeyPurposes.All.SelectMany(purpose => new[]
                {
                    KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:startup-guards", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
                    KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", "startup-guards"),
                }),
                .. settings,
            ]));
            builder.ConfigureTestServices(services =>
            {
                if (privilegeSource)
                {
                    services.TryAddSingleton<IPrivilegeSource, NoGrants>();
                }
                else
                {
                    services.RemoveAll<IPrivilegeSource>();
                }

                // The registry as AddYafUnsafeOption registers it: one instance, read here before the host is built.
                UnsafeOptions =
                [
                    .. services
                        .Where(descriptor => descriptor.ServiceType == typeof(UnsafeOptionsRegistry) && !descriptor.IsKeyedService)
                        .Select(descriptor => descriptor.ImplementationInstance)
                        .OfType<UnsafeOptionsRegistry>()
                        .FirstOrDefault()?.Entries.Keys ?? [],
                ];

                // YafCorsOptions is among the services, as the type argument of its options registrations, once the app calls AddCors.
                CorsRegistered = services.Any(descriptor =>
                    descriptor.ServiceType.IsGenericType && descriptor.ServiceType.GenericTypeArguments.Contains(typeof(YafCorsOptions)));

                var lifetime = services.Last(descriptor => descriptor.ServiceType == typeof(IHostLifetime) && !descriptor.IsKeyedService);
                services.AddSingleton<IHostLifetime>(provider => lifetime switch
                {
                    { ImplementationInstance: IHostLifetime instance } => new GatedLifetime(_gate.Task, instance, owned: false),
                    { ImplementationFactory: { } create } => new GatedLifetime(_gate.Task, (IHostLifetime)create(provider), owned: true),
                    _ => new GatedLifetime(
                        _gate.Task, (IHostLifetime)ActivatorUtilities.CreateInstance(provider, lifetime.ImplementationType!), owned: true),
                });
            });
        }

        // The app's entry point builds the host on a thread of its own and goes on to run it, and its Run disposes the host when the start
        // fails. The start therefore waits at the gate until host.StartAsync has read host.Services on this thread (before its first await),
        // so that no read here meets a disposed container.
        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = builder.Build();
            try
            {
                var start = host.StartAsync();
                _gate.TrySetResult();
                start.GetAwaiter().GetResult();
                return host;
            }
            catch
            {
                _gate.TrySetResult();
                host.Dispose();
                throw;
            }
        }
    }

    // The app's host lifetime, whose start first waits for the gate to open.
    private sealed class GatedLifetime(Task gate, IHostLifetime inner, bool owned) : IHostLifetime, IDisposable
    {
        public async Task WaitForStartAsync(CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            await inner.WaitForStartAsync(cancellationToken).ConfigureAwait(false);
        }

        public Task StopAsync(CancellationToken cancellationToken) => inner.StopAsync(cancellationToken);

        public void Dispose()
        {
            if (owned && inner is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    // The stand-in for the app's privilege source: it grants nothing.
    private sealed class NoGrants : IPrivilegeSource
    {
        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(new HashSet<PermissionGrant>());
    }
}
