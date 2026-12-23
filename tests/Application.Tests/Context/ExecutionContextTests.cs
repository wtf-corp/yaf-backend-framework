using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Testing;

namespace Application.Tests.Context;

public sealed class ExecutionContextTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a01"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("3a3e9c7d-1f6b-4c55-8d0e-6a2b9f4e1c02"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("b5d1e2f3-0a4c-4e6b-9c7d-1e2f3a4b5c03"));
    private static readonly TenantId s_other = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a04"));

    [Fact]
    public void Current_WithoutAScope_ThrowsMissingExecutionContext()
    {
        var accessor = new ExecutionContextScope();

        var act = () => accessor.Current;

        act.Should().Throw<MissingExecutionContextException>().Which.Should().BeAssignableTo<InvalidOperationException>();
    }

    [Fact]
    public void Begin_SetsTheContextForTheScope()
    {
        var accessor = new ExecutionContextScope();
        var initiator = new PrincipalRef(PrincipalKind.User, s_user);
        var seed = new ExecutionContextSeed(s_tenant, Principal.System("job:send-reminders"), initiator, s_correlation, "job");
        using var activity = new Activity("test");
        activity.SetIdFormat(ActivityIdFormat.W3C).Start();

        using (accessor.Begin(seed))
        {
            var context = accessor.Current;

            context.TenantId.Should().Be(s_tenant);
            context.Actor.Should().BeSameAs(seed.Actor);
            context.Initiator.Should().Be(initiator);
            context.CorrelationId.Should().Be(s_correlation);
            context.TraceParent.Should().Be(activity.Id);
            context.Origin.Should().Be("job");
            context.AdditionalTenants.Should().BeEmpty();
            context.IdempotencyKey.Should().BeNull();
        }

        var afterwards = () => accessor.Current;
        afterwards.Should().Throw<MissingExecutionContextException>();
    }

    [Fact]
    public void Begin_Twice_Throws()
    {
        var factory = new ExecutionContextScope();
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http");
        factory.Begin(seed).Dispose();

        var act = () => factory.Begin(seed);

        act.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Principal_System_RequiresAReason(string? reason)
    {
        var system = () => Principal.System(reason!);
        var service = () => Principal.Service(reason!);

        system.Should().Throw<ArgumentException>();
        service.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Principal_System_KeepsTheReason()
    {
        (Principal.System("cron:purge").Kind, Principal.System("cron:purge").Name).Should().Be((PrincipalKind.System, "cron:purge"));
        (Principal.Service("billing").Kind, Principal.Service("billing").Name).Should().Be((PrincipalKind.Service, "billing"));
        (Principal.Anonymous.Kind, Principal.Anonymous.Name).Should().Be((PrincipalKind.Anonymous, (string?)null));
    }

    [Fact]
    public void Principal_User_KeepsTheUserId()
    {
        var principal = Principal.User(s_user);

        principal.Kind.Should().Be(PrincipalKind.User);
        principal.UserId.Should().Be(s_user);
        principal.Name.Should().BeNull();
        principal.AuthenticationMethods.Should().BeEmpty();
        principal.AuthenticationContext.Should().BeNull();
    }

    [Fact]
    public void User_WithMethods_KeepsThem()
    {
        var methods = new List<string> { "pwd", "otp" };

        var principal = Principal.User(s_user, methods, "urn:example:acr:2");
        methods.Add("hwk");

        principal.Kind.Should().Be(PrincipalKind.User);
        principal.UserId.Should().Be(s_user);
        principal.AuthenticationMethods.Should().Equal("pwd", "otp");
        principal.AuthenticationContext.Should().Be("urn:example:acr:2");
    }

    [Fact]
    public void Service_WithoutAuthenticationMethods_HasNone()
    {
        var principal = Principal.Service("billing");

        principal.AuthenticationMethods.Should().BeEmpty();
        principal.AuthenticationContext.Should().BeNull();
    }

    [Fact]
    public void Service_WithAuthenticationMethods_KeepsACopy()
    {
        var methods = new List<string> { "api-key" };

        var principal = Principal.Service("billing", methods);
        methods.Add("pwd");

        principal.Kind.Should().Be(PrincipalKind.Service);
        principal.Name.Should().Be("billing");
        principal.UserId.Should().BeNull();
        principal.AuthenticationMethods.Should().Equal("api-key");
        principal.AuthenticationContext.Should().BeNull();
    }

    [Fact]
    public void Service_NullAuthenticationMethods_Throws()
    {
        var service = () => Principal.Service("billing", null!);

        service.Should().Throw<ArgumentNullException>().WithParameterName("authenticationMethods");
    }

    [Fact]
    public void Seed_AdditionalTenants_ReachTheContext()
    {
        var accessor = new ExecutionContextScope();
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http") { AdditionalTenants = new HashSet<TenantId> { s_other } };

        using (accessor.Begin(seed))
        {
            accessor.Current.AdditionalTenants.Should().BeEquivalentTo([s_other]);
        }
    }

    [Fact]
    public void Seed_WithTheEmptyTenantId_Throws()
    {
        var empty = TenantId.From(Guid.Empty);

        var created = () => new ExecutionContextSeed(empty, Principal.User(s_user), null, s_correlation, "http");
        var copied = () => new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http") with { TenantId = empty };

        created.Should().Throw<ArgumentException>().WithParameterName("TenantId");
        copied.Should().Throw<ArgumentException>().WithParameterName("TenantId");
    }

    [Fact]
    public void Seed_WithoutATenant_IsStillAllowed()
    {
        var seed = new ExecutionContextSeed(null, Principal.System("job:purge"), null, s_correlation, "job");
        var copy = new ExecutionContextSeed(s_tenant, Principal.System("job:purge"), null, s_correlation, "job") with { TenantId = null };

        seed.TenantId.Should().BeNull();
        copy.TenantId.Should().BeNull();
    }

    [Fact]
    public void Seed_WithARealTenant_IsUnchanged()
    {
        var accessor = new ExecutionContextScope();
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http") with { TenantId = s_other };

        using (accessor.Begin(seed))
        {
            seed.TenantId.Should().Be(s_other);
            accessor.Current.TenantId.Should().Be(s_other);
        }
    }

    [Fact]
    public void AdditionalTenants_WithTheEmptyId_Throw()
    {
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http");

        var widened = () => seed with { AdditionalTenants = new HashSet<TenantId> { s_other, TenantId.From(Guid.Empty) } };

        widened.Should().Throw<ArgumentException>().WithParameterName("AdditionalTenants");
    }

    [Fact]
    public void IdempotencyKey_ComesFromTheSeed()
    {
        var accessor = new ExecutionContextScope();
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http") { IdempotencyKey = "order-42" };

        using (accessor.Begin(seed))
        {
            accessor.Current.IdempotencyKey.Should().Be("order-42");
        }
    }

    [Fact]
    public void Seed_WithoutAKey_HasNone()
    {
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http");
        var copy = seed with { IdempotencyKey = "order-42" } with { IdempotencyKey = null };

        seed.IdempotencyKey.Should().BeNull();
        copy.IdempotencyKey.Should().BeNull();
    }

    [Fact]
    public void Seed_RefusesAnEmptyKey()
    {
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http");

        var keyed = () => seed with { IdempotencyKey = string.Empty };

        keyed.Should().Throw<ArgumentException>().WithParameterName("IdempotencyKey");
    }

    [Fact]
    public void AddYafApplication_RegistersTheScopedAccessor()
    {
        using var provider = Build(new ServiceCollection());
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        var accessor = first.ServiceProvider.GetRequiredService<IExecutionContextAccessor>();

        accessor.Should().BeOfType<ExecutionContextScope>();
        first.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Should().BeSameAs(accessor);
        second.ServiceProvider.GetRequiredService<IExecutionContextAccessor>().Should().NotBeSameAs(accessor);
    }

    [Fact]
    public void AddYafApplication_KeepsAnAccessorTheHostRegisteredFirst()
    {
        var fake = FakeExecutionContext.ForUser(s_user, s_tenant);
        using var provider = Build(new ServiceCollection().AddSingleton<IExecutionContextAccessor>(fake));
        using var scope = provider.CreateScope();

        var accessor = scope.ServiceProvider.GetRequiredService<IExecutionContextAccessor>();

        accessor.Should().BeSameAs(fake);
    }

    [Fact]
    public void TenantScope_ReadsTheContext()
    {
        using var provider = Build(new ServiceCollection());
        using var scope = provider.CreateScope();
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http") { AdditionalTenants = new HashSet<TenantId> { s_other } };

        using var context = scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed);
        var tenantScope = scope.ServiceProvider.GetRequiredService<ITenantScope>();

        (tenantScope.TenantId, tenantScope.IsCrossTenant).Should().Be((s_tenant, false));
        tenantScope.AdditionalTenants.Should().BeEquivalentTo([s_other]);
    }

    [Fact]
    public void TenantScope_WithoutAContext_HasNoTenant()
    {
        using var provider = Build(new ServiceCollection());
        using var scope = provider.CreateScope();

        var tenantScope = scope.ServiceProvider.GetRequiredService<ITenantScope>();

        (tenantScope.TenantId, tenantScope.IsCrossTenant).Should().Be(((TenantId?)null, false));
        tenantScope.AdditionalTenants.Should().BeEmpty();
    }

    [Fact]
    public void TenantScope_ReadsAnAccessorTheHostRegistered()
    {
        var fake = FakeExecutionContext.ForUser(s_user, s_tenant);
        var services = new ServiceCollection().AddYafApplication(_ => { }).AddSingleton<IExecutionContextAccessor>(fake);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var tenantScope = scope.ServiceProvider.GetRequiredService<ITenantScope>();

        tenantScope.TenantId.Should().Be(s_tenant);
    }

    [Fact]
    [Control("S6")]
    public void SystemActorWithInitiator_ScopeHasSystemPrincipalAndPseudonymisedInitiator()
    {
        var seed = new ExecutionContextSeed(s_tenant, Principal.System("job:send-reminders"), new PrincipalRef(PrincipalKind.User, s_user), s_correlation, "job");

        var scope = LogInside(seed);

        scope["yaf.principal"].Should().Be("system:job:send-reminders");
        scope["yaf.initiator"].Should().Be($"user:{HmacLikeRedactor.Pseudonym(s_user.ToString())}");
    }

    [Fact]
    [Control("S6")]
    public void UserActor_IdIsPseudonymised()
    {
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http");

        var scope = LogInside(seed);

        scope["yaf.principal"].Should().Be($"user:{HmacLikeRedactor.Pseudonym(s_user.ToString())}");
        scope.Should().NotContainKey("yaf.initiator");
    }

    [Fact]
    public void Scope_HasTenantCorrelationIdAndOrigin()
    {
        var seed = new ExecutionContextSeed(s_tenant, Principal.Service("billing"), null, s_correlation, "http");

        var scope = LogInside(seed);

        scope["yaf.tenant_id"].Should().Be(s_tenant.ToString());
        scope["yaf.correlation_id"].Should().Be(s_correlation.ToString());
        scope["yaf.origin"].Should().Be("http");
        scope["yaf.principal"].Should().Be("service:billing");
    }

    [Fact]
    [Control("S6")]
    public void ClearUserId_IsInNoScopeValue()
    {
        using var capture = new ScopeCapture();
        var seed = new ExecutionContextSeed(s_tenant, Principal.User(s_user), new PrincipalRef(PrincipalKind.User, s_user), s_correlation, "http");

        LogInside(seed, capture);

        var clear = s_user.ToString();
        var scopes = capture.Records.Should().ContainSingle().Which.Scopes;
        scopes.Should().ContainSingle();
        scopes.Should().NotContain(scope => (scope.ToString() ?? string.Empty).Contains(clear, StringComparison.Ordinal));
        scopes.SelectMany(scope => ScopeValues(scope).Values).Should().NotContain(value => (value ?? string.Empty).Contains(clear, StringComparison.Ordinal));
    }

    [Fact]
    public void ScopeEnds_WithTheContext()
    {
        using var capture = new ScopeCapture();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(capture));
        var contexts = new ExecutionContextScope(factory, new HmacLikeRedactorProvider());
        var logger = factory.CreateLogger("Test");

        contexts.Begin(new ExecutionContextSeed(s_tenant, Principal.User(s_user), null, s_correlation, "http")).Dispose();
        Write(logger, "after");

        capture.Records.Should().ContainSingle().Which.Scopes.Should().BeEmpty();
    }

    private static Dictionary<string, string?> LogInside(ExecutionContextSeed seed)
    {
        using var capture = new ScopeCapture();
        return LogInside(seed, capture);
    }

    private static Dictionary<string, string?> LogInside(ExecutionContextSeed seed, ScopeCapture capture)
    {
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(capture));
        var contexts = new ExecutionContextScope(factory, new HmacLikeRedactorProvider());
        var logger = factory.CreateLogger("Test");

        using (contexts.Begin(seed))
        {
            Write(logger, "inside");
        }

        return ScopeValues(capture.Records.Should().ContainSingle().Which.Scopes.Should().ContainSingle().Subject);
    }

    private static void Write(ILogger logger, string message) => logger.Log(LogLevel.Information, default, message, null, (state, _) => state);

    private static Dictionary<string, string?> ScopeValues(object scope) =>
        (scope as IEnumerable<KeyValuePair<string, object?>> ?? []).ToDictionary(pair => pair.Key, pair => pair.Value?.ToString());

    private static ServiceProvider Build(IServiceCollection services) =>
        services.AddYafApplication(_ => { }).BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

    /// <summary>A logger provider that records, for each log record, the scopes it was written in.</summary>
    private sealed class ScopeCapture : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public List<(string Message, List<object> Scopes)> Records { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

        public void Dispose()
        {
        }

        private sealed class Logger(ScopeCapture capture) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => capture._scopes.Push(state);

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var scopes = new List<object>();
                capture._scopes.ForEachScope((scope, list) => list.Add(scope!), scopes);
                capture.Records.Add((formatter(state, exception), scopes));
            }
        }
    }

    /// <summary>Redacts <c>Personal</c> values to a keyed-hash-like pseudonym, as the HMAC redactor would, and leaves every other value as it is.</summary>
    private sealed class HmacLikeRedactorProvider : IRedactorProvider
    {
        private static readonly DataClassificationSet s_personal = new(YafTaxonomy.Personal);

        public Redactor GetRedactor(DataClassificationSet classifications) =>
            s_personal.Equals(classifications) ? new HmacLikeRedactor() : NullRedactor.Instance;
    }

    private sealed class HmacLikeRedactor : Redactor
    {
        public static string Pseudonym(string value) =>
            $"k1:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test-key:" + value)))[..16]}";

        public override int GetRedactedLength(ReadOnlySpan<char> input) => Pseudonym(input.ToString()).Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            var pseudonym = Pseudonym(source.ToString());
            pseudonym.AsSpan().CopyTo(destination);
            return pseudonym.Length;
        }
    }
}
