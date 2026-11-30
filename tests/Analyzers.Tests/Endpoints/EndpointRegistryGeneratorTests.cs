using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Hosting;
using YAF.Analyzers.Endpoints;
using YAF.Http.MinimalApis.Registration;

namespace Analyzers.Tests.Endpoints;

public sealed class EndpointRegistryGeneratorTests
{
    private const string Usings = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        using YAF.Http.MinimalApis;

        """;

    [Fact]
    public async Task TwoEndpoints_RegistryMapsBoth()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed class ListSessions : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/sessions", context => Task.CompletedTask);
            }
            internal sealed class GetSession : IEndpoint
            {
                static void IEndpoint.Map(IEndpointRouteBuilder routes) => routes.MapGet("/sessions/{id}", context => Task.CompletedTask);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.GetType().IsPublic.Should().BeFalse();
        registry.GetType().IsNestedPublic.Should().BeFalse();
        registry.GetType().Name.Should().EndWith("YafEndpointRegistry");
        Routes(registry).Should().Equal("/sessions", "/sessions/{id}");
    }

    [Fact]
    public async Task NoEndpoint_EmitsNothing()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed class Plain;
            public interface ISessionEndpoint : IEndpoint;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        result.Assembly!.GetCustomAttribute<YafEndpointsAttribute>().Should().BeNull();
    }

    [Fact]
    public async Task AbstractEndpoint_IsSkipped()
    {
        const string source = Usings + """
            namespace Probe;
            public abstract class SessionEndpoint : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/abstract", context => Task.CompletedTask);
            }
            public sealed class ListSessions : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/sessions", context => Task.CompletedTask);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Routes(Registry(result)).Should().Equal("/sessions");
    }

    [Fact]
    public async Task PrivateOrGenericEndpoint_IsSkipped()
    {
        const string source = Usings + """
            namespace Probe;
            public static class Hidden
            {
                private sealed class Secret : IEndpoint
                {
                    public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/secret", context => Task.CompletedTask);
                }
            }
            public sealed class Generic<T> : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/generic", context => Task.CompletedTask);
            }
            public sealed class ListSessions : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/sessions", context => Task.CompletedTask);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Routes(Registry(result)).Should().Equal("/sessions");
    }

    [Fact]
    public async Task FriendAssemblyWithEndpoints_BuildsWithoutClash()
    {
        const string first = Usings + """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Second")]
            namespace First;
            internal sealed class ListSessions : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/sessions", context => Task.CompletedTask);
            }
            """;
        const string second = Usings + """
            namespace Second;
            internal sealed class ListSpeakers : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/speakers", context => Task.CompletedTask);
            }
            """;

        using var firstResult = await RunAsync(first, "First");
        using var secondResult = await RunAsync(second, "Second", [MetadataReference.CreateFromImage(firstResult.Image)]);

        firstResult.Diagnostics.Should().BeEmpty();
        secondResult.Diagnostics.Should().BeEmpty();
        Routes(Registry(firstResult)).Should().Equal("/sessions");
        Routes(Registry(secondResult)).Should().Equal("/speakers");
    }

    [Fact]
    public async Task Registry_MapHelper_RequiresAParameterlessConstructor()
    {
        const string source = Usings + """
            namespace Probe;
            internal sealed class ListSessions : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/sessions", context => Task.CompletedTask);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var helper = Registry(result).GetType().GetMethod("MapEndpoint", BindingFlags.NonPublic | BindingFlags.Static);
        helper.Should().NotBeNull();
        helper!.GetGenericArguments().Single().GenericParameterAttributes
            .Should().HaveFlag(GenericParameterAttributes.DefaultConstructorConstraint);
    }

    [Fact]
    public async Task EndpointWithoutPublicParameterlessConstructor_IsStillMapped()
    {
        const string source = Usings + """
            namespace Probe;
            internal sealed class WithParameter : IEndpoint
            {
                public WithParameter(string name) => Name = name;
                public string Name { get; }
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/parameter", context => Task.CompletedTask);
            }
            public sealed class WithPrivateConstructor : IEndpoint
            {
                private WithPrivateConstructor()
                {
                }
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/private", context => Task.CompletedTask);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Routes(Registry(result)).Should().Equal("/parameter", "/private");
    }

    private static Task<HarnessResult> RunAsync(string source, string assemblyName = "Snippet", IEnumerable<MetadataReference>? references = null) =>
        GeneratorHarness.RunAsync(source, [new EndpointRegistryGenerator()], assemblyName: assemblyName, references: references);

    /// <summary>The registry the assembly's attribute names, created as <c>MapEndpoints&lt;TMarker&gt;()</c> creates it.</summary>
    private static IEndpointRegistry Registry(HarnessResult result)
    {
        var attribute = result.Assembly!.GetCustomAttribute<YafEndpointsAttribute>();
        attribute.Should().NotBeNull("the generator emits [assembly: YafEndpoints(...)]");
        return (IEndpointRegistry)Activator.CreateInstance(attribute!.Registry)!;
    }

    /// <summary>The route patterns <paramref name="registry"/> maps on a new application, in order.</summary>
    private static List<string?> Routes(IEndpointRegistry registry)
    {
        using var app = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production }).Build();
        IEndpointRouteBuilder routes = app;
        registry.Map(routes);
        return [.. routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText)];
    }
}
