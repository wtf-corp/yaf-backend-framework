using System.Reflection;
using System.Text.Json;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using ReflectionAssembly = System.Reflection.Assembly;
using Type = System.Type;

namespace Architecture.Tests;

// Assembly references allowed by ADR-0003 ("Allow-list for core packages", "Enforcement"), 01 §6 item 2, 02 §12 item 1 and 15 §8 item 3.
public sealed class DependencyTests
{
    private const string AspireHosting = "YAF.Aspire.Hosting";

    private const string Cronos = "Cronos";

    private const string RabbitMqAdapter = "YAF.Messaging.RabbitMq";

    private const string RabbitMqClient = "RabbitMQ.Client";

    private static readonly ReflectionAssembly s_core = ReflectionAssembly.Load("YAF.Core");

    private static readonly ReflectionAssembly s_domain = ReflectionAssembly.Load("YAF.Domain");

    private static readonly ReflectionAssembly s_testing = ReflectionAssembly.Load("YAF.Testing");

    // The folder of the ASP.NET Core shared framework this test runs on (Microsoft.AspNetCore.App).
    private static readonly string s_aspNetCoreSharedFramework =
        Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Http.HttpContext).Assembly.Location)!;

    // The packages of the thin slice (specs/0013-thin-slice/plan.md#T60).
    private static readonly string[] s_thinSlice =
    [
        "YAF.Application", "YAF.Infrastructure", "YAF.Persistence.EfCore", "YAF.Persistence.EfCore.PostgreSql", "YAF.Http",
        "YAF.Http.MinimalApis", "YAF.Testing.Integration",
    ];

    private static readonly ArchUnitNET.Domain.Architecture s_architecture = new ArchLoader()
        .LoadAssemblies([s_core, ReflectionAssembly.Load("YAF.Analyzers"), s_domain, s_testing, .. s_thinSlice.Select(ReflectionAssembly.Load)])
        .Build();

    public static TheoryData<string> ThinSlicePackages => new(s_thinSlice);

    [Fact]
    public void Core_ReferencesOnlyAllowList()
    {
        var references = ReferencedAssemblyNames("YAF.Core");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForCore(name));
    }

    [Fact]
    public void Analyzers_ReferencesOnlyRoslyn()
    {
        var references = ReferencedAssemblyNames("YAF.Analyzers");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForAnalyzers(name));
    }

    [Fact]
    public void Core_HasNoPublicTypeInInternalNamespace()
    {
        var rule = Types().That().ResideInAssembly(s_core).And().ArePublic()
            .Should().NotResideInNamespaceMatching(@"(^|\.)Internal(\.|$)");

        rule.Check(s_architecture);
    }

    [Fact]
    public void Domain_ReferencesOnlyCore()
    {
        var references = ReferencedAssemblyNames("YAF.Domain");

        references.Should().Contain("YAF.Core").And.OnlyContain(name => IsAllowedForDomain(name));
    }

    [Fact]
    public void Testing_ReferencesOnlyAllowList()
    {
        var references = ReferencedAssemblyNames("YAF.Testing");

        references.Should().Contain("YAF.Domain").And.OnlyContain(name => IsAllowedForTesting(name) || name == "ArchUnitNET"); // ADR-0033
    }

    [Fact]
    public void Domain_HasNoPublicTypeInInternalNamespace()
    {
        var rule = Types().That().ResideInAssembly(s_domain).And().ArePublic()
            .Should().NotResideInNamespaceMatching(@"(^|\.)Internal(\.|$)");

        rule.Check(s_architecture);
    }

    [Fact]
    public void Testing_HasNoPublicTypeInInternalNamespace()
    {
        var rule = Types().That().ResideInAssembly(s_testing).And().ArePublic()
            .Should().NotResideInNamespaceMatching(@"(^|\.)Internal(\.|$)");

        rule.Check(s_architecture);
    }

    [Fact]
    public void Application_ReferencesOnlyDomainCoreAndPlatform()
    {
        var references = ReferencedAssemblyNames("YAF.Application");

        references.Should().Contain("YAF.Domain").And.OnlyContain(name => IsAllowedForApplication(name));
    }

    [Fact]
    public void Infrastructure_ReferencesOnlyApplicationAndPlatform()
    {
        var references = ReferencedAssemblyNames("YAF.Infrastructure");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForInfrastructure(name));
    }

    // Read from the declared dependencies: the compiled assembly names YAF.Infrastructure only once it uses one of its types.
    [Fact]
    public void PersistenceEfCore_ReferencesInfrastructure()
    {
        var dependencies = DeclaredDependencies("YAF.Persistence.EfCore");

        dependencies.Should().Contain("YAF.Infrastructure");
    }

    [Fact]
    public void PersistenceEfCore_ReferencesOnlyAllowList()
    {
        var references = ReferencedAssemblyNames("YAF.Persistence.EfCore");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForPersistenceEfCore(name));
    }

    [Fact]
    public void PersistencePostgreSql_ReferencesOnlyAllowList()
    {
        var references = ReferencedAssemblyNames("YAF.Persistence.EfCore.PostgreSql");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForPersistencePostgreSql(name));
    }

    [Fact]
    public void Http_ReferencesNeitherSanitizerNorVersioning()
    {
        var references = ReferencedAssemblyNames("YAF.Http");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForHttp(name));
    }

    [Fact]
    public void HttpMinimalApis_ReferencesOnlyAllowList()
    {
        var references = ReferencedAssemblyNames("YAF.Http.MinimalApis");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForHttpMinimalApis(name));
    }

    // ADR-0003's row for YAF.Http and its style packages, which the controllers package shares with YAF.Http.MinimalApis. The declared
    // dependencies are read too: a reference the code does not use leaves no trace in the assembly.
    [Fact]
    public void HttpControllers_ReferencesOnlyAllowList()
    {
        var references = ReflectionAssembly.Load("YAF.Http.Controllers").GetReferencedAssemblies().Select(reference => reference.Name!);
        var declared = DeclaredDependencies("YAF.Http.Controllers");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForHttpMinimalApis(name));
        declared.Should().Contain("YAF.Http").And.OnlyContain(name => IsAllowedForHttpMinimalApis(name));
    }

    [Fact]
    public void TestingIntegration_ReferencesOnlyAllowList()
    {
        var references = ReferencedAssemblyNames("YAF.Testing.Integration");

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForTestingIntegration(name));
    }

    [Fact]
    public void Testing_AllowsApplication()
    {
        var allowed = IsAllowedForTesting("YAF.Application");

        allowed.Should().BeTrue();
    }

    // A NuGet package is a new dependency that needs its ADR-0003 review, whatever its name.
    [Fact]
    public void HttpDependencies_AspNetCoreNuGetPackage_IsRefused()
    {
        var allowed = IsAllowedForHttp("Microsoft.AspNetCore.Mvc.Versioning");

        allowed.Should().BeFalse();
    }

    // ADR-0035: the JWT bearer package and the IdentityModel assemblies it brings, each by exact name.
    [Fact]
    public void HttpDependencies_JwtBearer_IsAllowed()
    {
        string[] names =
        [
            "Microsoft.AspNetCore.Authentication.JwtBearer", "Microsoft.IdentityModel.Protocols.OpenIdConnect",
            "Microsoft.IdentityModel.Protocols", "Microsoft.IdentityModel.Tokens", "Microsoft.IdentityModel.JsonWebTokens",
            "Microsoft.IdentityModel.Logging", "Microsoft.IdentityModel.Abstractions",
        ];

        names.Should().OnlyContain(name => IsAllowedForHttp(name));
    }

    // ADR-0035 decision 2: YAF.Testing.Integration signs test tokens with the IdentityModel types it receives through YAF.Http.
    [Fact]
    public void TestingIntegrationDependencies_IdentityModel_IsAllowed()
    {
        string[] names = ["Microsoft.IdentityModel.Tokens", "Microsoft.IdentityModel.JsonWebTokens"];

        names.Should().OnlyContain(name => IsAllowedForTestingIntegration(name));
    }

    // ADR-0037: the diagnostics middleware package by exact name, and the Microsoft.Extensions packages it brings.
    [Fact]
    public void HttpDependencies_DiagnosticsMiddleware_IsAllowed()
    {
        string[] names =
        [
            "Microsoft.AspNetCore.Diagnostics.Middleware", "Microsoft.Extensions.Telemetry", "Microsoft.Extensions.Telemetry.Abstractions",
            "Microsoft.Extensions.Compliance.Redaction", "Microsoft.Extensions.AmbientMetadata.Application",
            "Microsoft.Extensions.DependencyInjection.AutoActivation",
        ];

        names.Should().OnlyContain(name => IsAllowedForHttp(name));
    }

    // ADR-0003's row for YAF.Testing (ADR-0033): nothing beyond YAF.Application's row, which holds the Microsoft.Extensions assemblies.
    [Fact]
    public void TestingDependencies_DiagnosticsTesting_IsAllowed()
    {
        string[] names =
            ["Microsoft.Extensions.Diagnostics.Testing", "Microsoft.Extensions.Logging.Abstractions", "Microsoft.Extensions.Telemetry.Abstractions"];

        names.Should().OnlyContain(name => IsAllowedForTesting(name));
    }

    // ADR-0044 decision 2: YAF packages, the Microsoft.Extensions assemblies, the .NET libraries and the broker vendor's client.
    [Fact]
    public void RabbitMqDependencies_AreAllowed()
    {
        var references = ReflectionAssembly.Load(RabbitMqAdapter).GetReferencedAssemblies().Select(reference => reference.Name!);
        var declared = DeclaredDependencies(RabbitMqAdapter);

        references.Should().NotBeEmpty().And.OnlyContain(name => IsAllowedForRabbitMq(name));
        declared.Should().Contain(RabbitMqClient).And.OnlyContain(name => IsAllowedForRabbitMq(name));
    }

    // ADR-0044 decision 1, ADR-0006: among the packages under src/, only the adapter declares or references the client. Test projects may
    // (decision 4), so only the YAF.* assemblies of this project's output are read; EveryPackageUnderSrc_IsRead keeps that list complete.
    [Fact]
    public void RabbitMqClient_IsReferencedOnlyByTheAdapter()
    {
        var packages = Directory.EnumerateFiles(AppContext.BaseDirectory, "YAF.*.dll").Select(Path.GetFileNameWithoutExtension).ToList();

        packages.Should().Contain(RabbitMqAdapter);
        packages.Where(package => package != RabbitMqAdapter
                && (DeclaredDependencies(package!).Contains(RabbitMqClient)
                    || ReflectionAssembly.Load(package!).GetReferencedAssemblies().Any(reference => reference.Name == RabbitMqClient)))
            .Should().BeEmpty();
    }

    // ADR-0045 decision 2: YAF.Aspire.Hosting declares Aspire.Hosting and Aspire.Hosting.RabbitMQ and nothing else, so never
    // Aspire.Hosting.AppHost, whose build assets would make it an AppHost (research §3); no other package under src/ declares or references
    // an Aspire package or YAF.Aspire.Hosting. Only the YAF.* assemblies of this project's output are read, as for the RabbitMQ client.
    [Fact]
    public void AspireHosting_IsReferencedOnlyByItsPackages()
    {
        var packages = Directory.EnumerateFiles(AppContext.BaseDirectory, "YAF.*.dll").Select(Path.GetFileNameWithoutExtension).ToList();
        var declared = DeclaredDependencies(AspireHosting);
        var references = ReflectionAssembly.Load(AspireHosting).GetReferencedAssemblies().Select(reference => reference.Name!);

        declared.Should().BeEquivalentTo("Aspire.Hosting", "Aspire.Hosting.RabbitMQ");
        references.Should().Contain("Aspire.Hosting.RabbitMQ")
            .And.OnlyContain(name => name.StartsWith("System.", StringComparison.Ordinal) || name == "Aspire.Hosting" || name == "Aspire.Hosting.RabbitMQ");
        packages.Where(package => package != AspireHosting
                && (DeclaredDependencies(package!).Any(IsAspire)
                    || ReflectionAssembly.Load(package!).GetReferencedAssemblies().Any(reference => IsAspire(reference.Name!))))
            .Should().BeEmpty();
    }

    // ADR-0013 (enforcement), ADR-0003: YAF.Infrastructure declares Cronos, and no other package under src/ declares or references it.
    // Only the YAF.* assemblies of this project's output are read, as for the RabbitMQ client.
    [Fact]
    public void Cronos_IsReferencedByInfrastructureAlone()
    {
        var packages = Directory.EnumerateFiles(AppContext.BaseDirectory, "YAF.*.dll").Select(Path.GetFileNameWithoutExtension).ToList();

        DeclaredDependencies("YAF.Infrastructure").Should().Contain(Cronos);
        packages.Where(package => package != "YAF.Infrastructure"
                && (DeclaredDependencies(package!).Contains(Cronos)
                    || ReflectionAssembly.Load(package!).GetReferencedAssemblies().Any(reference => reference.Name == Cronos)))
            .Should().BeEmpty();
    }

    // ADR-0013 (enforcement): no public or protected member of a YAF package names a Cronos type; CronSchedule hides it.
    [Fact]
    public void Cronos_AppearsInNoPublicSignature()
    {
        var packages = Directory.EnumerateFiles(AppContext.BaseDirectory, "YAF.*.dll").Select(Path.GetFileNameWithoutExtension).ToList();

        packages.Should().Contain("YAF.Infrastructure");
        packages.SelectMany(package => ReflectionAssembly.Load(package!).GetExportedTypes())
            .SelectMany(type => SignatureTypes(type).Where(IsFromCronos).Select(found => $"{type.FullName}: {found}"))
            .Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(ThinSlicePackages))]
    public void ThinSlicePackage_HasNoPublicTypeInInternalNamespace(string assemblyName)
    {
        var rule = Types().That().ResideInAssembly(ReflectionAssembly.Load(assemblyName)).And().ArePublic()
            .Should().NotResideInNamespaceMatching(@"(^|\.)Internal(\.|$)").WithoutRequiringPositiveResults();

        rule.Check(s_architecture);
    }

    private static List<string> ReferencedAssemblyNames(string assemblyName) =>
        s_architecture.Assemblies.Single(assembly => assembly.Name == assemblyName).ReferencedAssemblyNames;

    // The project and package dependencies the build declared for a library, from this test application's deps.json.
    private static List<string> DeclaredDependencies(string library)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Architecture.Tests.deps.json")));
        // A runtime identifier adds a target named "<framework>/<rid>"; the one without it lists every library.
        var target = document.RootElement.GetProperty("targets").EnumerateObject().Single(property => !property.Name.Contains('/', StringComparison.Ordinal)).Value;
        var entry = target.EnumerateObject().Single(property => property.Name.StartsWith(library + "/", StringComparison.Ordinal)).Value;

        // A library without dependencies, such as YAF.Analyzers, has no such property.
        return entry.TryGetProperty("dependencies", out var dependencies)
            ? [.. dependencies.EnumerateObject().Select(dependency => dependency.Name)]
            : [];
    }

    // The types an exported type shows: its base type and interfaces, and those of its public and protected methods, constructors and
    // fields. Properties and events show their types through their accessors, which are methods.
    private static List<Type> SignatureTypes(Type type)
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.DeclaredOnly;

        var shown = new List<Type>(type.GetInterfaces());
        if (type.BaseType is { } baseType)
        {
            shown.Add(baseType);
        }

        foreach (var method in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared))
                     .Where(method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly))
        {
            shown.AddRange(method.GetParameters().Select(parameter => parameter.ParameterType));
            if (method is MethodInfo info)
            {
                shown.Add(info.ReturnType);
            }
        }

        shown.AddRange(type.GetFields(Declared).Where(field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly)
            .Select(field => field.FieldType));
        return shown;
    }

    private static bool IsFromCronos(Type type) =>
        type.HasElementType ? IsFromCronos(type.GetElementType()!)
        : type.Assembly.GetName().Name == Cronos || (type.IsGenericType && type.GetGenericArguments().Any(IsFromCronos));

    // The .NET libraries and the one third-party package of ADR-0003's row for YAF.Core.
    private static bool IsAllowedForCore(string name) =>
        name.StartsWith("System.", StringComparison.Ordinal)
        || name == "Microsoft.Extensions.Compliance.Abstractions";

    // ADR-0003's row for YAF.Domain: nothing beyond Core.
    private static bool IsAllowedForDomain(string name) =>
        name.StartsWith("System.", StringComparison.Ordinal) || name == "YAF.Core";

    // ADR-0003's row for YAF.Application: the Microsoft.Extensions abstractions, which come with the platform (specs/0013-thin-slice/research.md §3).
    private static bool IsAllowedForApplication(string name) =>
        IsAllowedForDomain(name) || name == "YAF.Domain" || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal);

    // ADR-0003's row for YAF.Infrastructure: YAF.Application's row plus Cronos.
    private static bool IsAllowedForInfrastructure(string name) =>
        IsAllowedForApplication(name) || name is "YAF.Application" or "Cronos";

    // ADR-0003's row for YAF.Persistence.EfCore: YAF.Application's row plus EF Core; Npgsql only in the PostgreSQL package (01 §3).
    private static bool IsAllowedForPersistenceEfCore(string name) =>
        IsAllowedForApplication(name)
        || name is "YAF.Application" or "YAF.Infrastructure" or "Microsoft.EntityFrameworkCore"
        || name.StartsWith("Microsoft.EntityFrameworkCore.", StringComparison.Ordinal);

    // ADR-0003's row for YAF.Persistence.EfCore.PostgreSql: YAF.Persistence.EfCore's plus Npgsql.
    private static bool IsAllowedForPersistencePostgreSql(string name) =>
        IsAllowedForPersistenceEfCore(name) || name is "YAF.Persistence.EfCore" or "Npgsql"
        || name.StartsWith("Npgsql.", StringComparison.Ordinal);

    // ADR-0003's row for YAF.Http, extended by ADR-0035 and ADR-0037: the ASP.NET Core shared framework, Microsoft.AspNetCore.OpenApi,
    // Microsoft.AspNetCore.Authentication.JwtBearer with the IdentityModel assemblies it brings, and Microsoft.AspNetCore.Diagnostics.Middleware
    // (its Microsoft.Extensions packages come with YAF.Application's row), each by exact name; no HTML sanitizer and no Asp.Versioning.
    // Any other Microsoft.AspNetCore.* or Microsoft.IdentityModel.* NuGet package is a new dependency.
    private static bool IsAllowedForHttp(string name) =>
        IsAllowedForApplication(name) || name is "YAF.Application" or "Microsoft.AspNetCore.OpenApi" || IsAspNetCoreSharedFramework(name)
        || name is "Microsoft.AspNetCore.Diagnostics.Middleware"
        || name is "Microsoft.AspNetCore.Authentication.JwtBearer" or "Microsoft.IdentityModel.Protocols.OpenIdConnect"
        or "Microsoft.IdentityModel.Protocols" or "Microsoft.IdentityModel.Tokens" or "Microsoft.IdentityModel.JsonWebTokens"
        or "Microsoft.IdentityModel.Logging" or "Microsoft.IdentityModel.Abstractions";

    private static bool IsAspNetCoreSharedFramework(string name) =>
        name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal) && File.Exists(Path.Combine(s_aspNetCoreSharedFramework, name + ".dll"));

    private static bool IsAllowedForHttpMinimalApis(string name) => IsAllowedForHttp(name) || name == "YAF.Http";

    // ADR-0003's row for YAF.Testing.Integration (test framework, Testcontainers, ASP.NET Core test host) and its references in 01 §3;
    // the IdentityModel assemblies come with YAF.Http's row (ADR-0035 decision 2).
    private static bool IsAllowedForTestingIntegration(string name) =>
        IsAllowedForTesting(name) || IsAllowedForHttp(name) || IsAllowedForPersistencePostgreSql(name)
        || name is "YAF.Testing" or "YAF.Http" or "YAF.Persistence.EfCore.PostgreSql" or "Testcontainers"
        or "Docker.DotNet" // the Docker client of Testcontainers, whose types its API exposes
        or "Microsoft.AspNetCore.Mvc.Testing" or "Microsoft.AspNetCore.TestHost" // the ASP.NET Core test host
        || name.StartsWith("Testcontainers.", StringComparison.Ordinal) || name.StartsWith("xunit.", StringComparison.Ordinal);

    // ADR-0044 decision 2: YAF.Infrastructure's row plus YAF.Infrastructure and RabbitMQ.Client, the one package under src/ that may name it.
    // The client's own dependencies are not the adapter's (ADR-0044, Context).
    private static bool IsAllowedForRabbitMq(string name) =>
        IsAllowedForInfrastructure(name) || name is "YAF.Infrastructure" or RabbitMqClient;

    // Aspire's packages and YAF.Aspire.Hosting, which brings them (ADR-0045 decision 2).
    private static bool IsAspire(string name) =>
        name == "Aspire.Hosting" || name.StartsWith("Aspire.Hosting.", StringComparison.Ordinal) || name == AspireHosting;

    // Pure helpers with no test framework, ASP.NET Core, EF Core or Testcontainers (15 §3, §8 item 3); the test clock wraps FakeTimeProvider.
    // YAF.Testing may reference YAF.Application and nothing beyond its row, which holds the Microsoft.Extensions assemblies
    // (01 §3, §6 item 2; ADR-0003's row for YAF.Testing, ADR-0033).
    private static bool IsAllowedForTesting(string name) => IsAllowedForApplication(name) || name == "YAF.Application";

    // netstandard (the target), Roslyn, and System.Collections.Immutable, which Roslyn's API exposes (specs/0006-core/plan.md, decision log).
    private static bool IsAllowedForAnalyzers(string name) =>
        name is "netstandard" or "System.Collections.Immutable" or "Microsoft.CodeAnalysis"
        || name.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal);
}
