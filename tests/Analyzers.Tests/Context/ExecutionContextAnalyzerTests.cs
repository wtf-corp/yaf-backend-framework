using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Context;

namespace Analyzers.Tests.Context;

public sealed class ExecutionContextAnalyzerTests
{
    private const string OwnContext = """
        using System.Collections.Generic;
        using YAF.Application.Context;
        using YAF.Core.Ids;
        namespace Probe;
        public sealed class OwnContext : IExecutionContext
        {
            public TenantId? TenantId => null;
            public Principal Actor => Principal.Anonymous;
            public PrincipalRef? Initiator => null;
            public CorrelationId CorrelationId => default;
            public string? TraceParent => null;
            public IReadOnlySet<TenantId> AdditionalTenants => new HashSet<TenantId>();
            public string? IdempotencyKey => null;
            public string Origin => "probe";
        }
        """;

    [Fact]
    public async Task OwnExecutionContext_IsReported()
    {
        using var result = await RunAsync(OwnContext);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("YAF4004");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        Text(diagnostic).Should().Be("OwnContext");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'OwnContext' implements 'IExecutionContext'; only YAF's entry points create an execution context");
    }

    [Fact]
    public async Task OwnAccessor_IsReported()
    {
        const string source = """
            using YAF.Application.Context;
            namespace Probe;
            public sealed class OwnAccessor(IExecutionContext current) : IExecutionContextAccessor
            {
                public IExecutionContext Current => current;
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("YAF4004");
        Text(diagnostic).Should().Be("OwnAccessor");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'OwnAccessor' implements 'IExecutionContextAccessor'; only YAF's entry points create an execution context");
    }

    [Fact]
    public async Task OwnTenantScope_IsReported()
    {
        const string source = """
            using System.Collections.Generic;
            using YAF.Application.Context;
            using YAF.Core.Ids;
            namespace Probe;
            public sealed class OwnTenantScope : ITenantScope
            {
                public TenantId? TenantId => null;
                public IReadOnlySet<TenantId> AdditionalTenants => new HashSet<TenantId>();
                public bool IsCrossTenant => true;
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("YAF4004");
        Text(diagnostic).Should().Be("OwnTenantScope");
    }

    [Fact]
    public async Task NewSeed_IsReported()
    {
        const string source = """
            using YAF.Application.Context;
            using YAF.Core.Ids;
            namespace Probe;
            public static class Seeds
            {
                public static ExecutionContextSeed Explicit() =>
                    new ExecutionContextSeed(null, Principal.Anonymous, null, default, "probe");

                public static ExecutionContextSeed TargetTyped() => new(null, Principal.Anonymous, null, default, "probe");
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().HaveCount(2).And.OnlyContain(diagnostic => diagnostic.Id == "YAF4004");
        result.Diagnostics.Select(Text).Should().BeEquivalentTo(
            """new ExecutionContextSeed(null, Principal.Anonymous, null, default, "probe")""",
            """new(null, Principal.Anonymous, null, default, "probe")""");
        result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'ExecutionContextSeed' is created here; only YAF's entry points create an execution context");
    }

    [Fact]
    public async Task ReadingTheContext_IsNotReported()
    {
        const string source = """
            using YAF.Application.Context;
            namespace Probe;
            public sealed class Reader(IExecutionContextAccessor accessor, ITenantScope scope)
            {
                public string Origin => accessor.Current.Origin;
                public bool Crosses => scope.IsCrossTenant;
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("YAF.Application")]
    [InlineData("YAF.Http")]
    [InlineData("YAF.Infrastructure")]
    [InlineData("YAF.Testing.Integration")]
    public async Task InsideYafEntryPoint_IsNotReported(string assemblyName)
    {
        using var result = await RunAsync(OwnContext, assemblyName);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task InsideYafTesting_IsNotReported()
    {
        using var result = await RunAsync(OwnContext, "YAF.Testing");

        result.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("YAF.Persistence.EfCore")]
    [InlineData("YAF.Persistence.EfCore.PostgreSql")]
    public async Task InsideYafPersistenceEfCore_IsNotReported(string assemblyName)
    {
        const string source = """
            using YAF.Application.Context;
            namespace Probe;
            public static class Seeds
            {
                public static ExecutionContextSeed Create() => new(null, Principal.Anonymous, null, default, "probe");
            }
            """;

        using var result = await RunAsync(source, assemblyName);

        result.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("YAF.Other")]
    [InlineData("YAF.Testing.Fakes")]
    [InlineData("yaf.testing")]
    public async Task AssemblyNamedYafOther_IsReported(string assemblyName)
    {
        using var result = await RunAsync(OwnContext, assemblyName);

        result.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("YAF4004");
    }

    private static Task<HarnessResult> RunAsync(string source, string assemblyName = "Snippet") =>
        GeneratorHarness.RunAsync(source, analyzers: [new ExecutionContextAnalyzer()], assemblyName: assemblyName);

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
