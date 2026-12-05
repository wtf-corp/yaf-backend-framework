using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Errors;
using YAF.Core.Results;

namespace Application.Tests.Errors;

// Until their load context has unloaded, every catalogue read over the default source lists the duplicate fixtures, so this class is a
// collection of its own that never runs in parallel with another test. It defines that collection itself: a separate definition class
// must be public, which CA1515 refuses in a test project (an executable).
[CollectionDefinition(DisableParallelization = true)]
[Collection<ErrorCatalogStartupTests>]
public sealed class ErrorCatalogStartupTests
{
    [Fact]
    public async Task Startup_TwoAssembliesShareACode_FailsNamingBothTypes()
    {
        var (message, context) = await StartOverTheFixturesAsync(StartFailureAsync);

        message.Should().ContainAll("dup.session.not_found", "ErrorsAlpha.Session+Errors", "ErrorsBeta.Session+Errors");
        IsCollected(context).Should().BeTrue();
    }

    [Fact]
    public async Task Startup_StartAsyncAlone_DoesNotCheck()
    {
        var (message, context) = await StartOverTheFixturesAsync(StartAloneThenStartingFailureAsync);

        message.Should().Contain("dup.session.not_found");
        IsCollected(context).Should().BeTrue();
    }

    [Fact]
    public async Task Startup_UniqueCodes_Starts()
    {
        using var host = BuildHost();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Startup_AttributeNamesNoRegistry_FailsNamingTheAssembly()
    {
        var (message, assembly) = await StartOverABadRegistryAsync();

        message.Should().ContainAll("BadRegistry", nameof(IErrorRegistry));
        IsCollected(assembly).Should().BeTrue();
    }

    /// <summary>
    /// Loads the two fixtures into a collectible context of their own (every dependency, <c>YAF.Core</c> included, comes from the default
    /// context), runs <paramref name="startFailure"/> over exactly them and unloads the context. Returns only the failure's message and a weak
    /// reference to the context, so that nothing outside this method keeps the context alive.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(string Message, WeakReference Context)> StartOverTheFixturesAsync(
        Func<IErrorCatalogAssemblySource, Task<string>> startFailure)
    {
        var context = new AssemblyLoadContext("ErrorFixtures", isCollectible: true);
        try
        {
            var source = new FixedAssemblySource(
                context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "ErrorsAlpha.dll")),
                context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "ErrorsBeta.dll")));
            return (await startFailure(source).ConfigureAwait(false), new WeakReference(context, trackResurrection: true));
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>
    /// Defines a collectible assembly whose only content is <c>[assembly: YafService("bad", typeof(object))]</c> and starts a host over it.
    /// Returns only the failure's message and a weak reference to the assembly.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(string Message, WeakReference Assembly)> StartOverABadRegistryAsync()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("BadRegistry"), AssemblyBuilderAccess.RunAndCollect);
        assembly.SetCustomAttribute(new CustomAttributeBuilder(typeof(YafServiceAttribute).GetConstructors().Single(), ["bad", typeof(object)]));
        var message = await StartFailureAsync(new FixedAssemblySource(assembly)).ConfigureAwait(false);
        return (message, new WeakReference(assembly, trackResurrection: true));
    }

    private static async Task<string> StartFailureAsync(IErrorCatalogAssemblySource source)
    {
        using var host = BuildHost(source);
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        return (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(false)).Which.Message;
    }

    /// <summary>Calls <c>StartAsync</c> of every hosted service, which must not fail, then the startup validators, which must.</summary>
    private static async Task<string> StartAloneThenStartingFailureAsync(IErrorCatalogAssemblySource source)
    {
        using var host = BuildHost(source);
        host.Services.GetServices<IStartupCheck>().OfType<ErrorCatalogStartupCheck>().Should().ContainSingle();
        var start = async () =>
        {
            foreach (var service in host.Services.GetServices<IHostedService>())
            {
                await service.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
            }
        };
        var starting = async () =>
        {
            foreach (var validator in host.Services.GetServices<IAsyncStartupValidator>())
            {
                await validator.ValidateAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
            }
        };

        await start.Should().NotThrowAsync().ConfigureAwait(false);
        return (await starting.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(false)).Which.Message;
    }

    /// <summary>A host with the application layer and no handlers; <paramref name="source"/>, if given, replaces the default assembly source.</summary>
    private static IHost BuildHost(IErrorCatalogAssemblySource? source = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddYafApplication(_ => { });
        if (source is not null)
        {
            builder.Services.Replace(ServiceDescriptor.Singleton(source));
        }

        return builder.Build();
    }

    /// <summary>Collects and pauses until the reference is dead or 10 s have passed; an unloading context goes once nothing holds it.</summary>
    private static bool IsCollected(WeakReference reference)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (!reference.IsAlive || Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(10))
            {
                return !reference.IsAlive;
            }

            Thread.Sleep(20);
        }
    }
}
