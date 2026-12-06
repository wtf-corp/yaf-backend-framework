using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Enrichment;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Testing;

namespace YAF.Application.Tests.Context;

public sealed class ExecutionContextLogEnricherTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("6d2a8e14-3b7c-4f9a-8e21-5c4b3a2f1e01"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("0e9b7c6d-5a4f-4e3d-9c2b-1a0f9e8d7c02"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("c4b3a2f1-e0d9-4c8b-a7f6-e5d4c3b2a103"));

    [Fact]
    public void Enrich_InsideAContext_AddsTheScopeValues()
    {
        var context = FakeExecutionContext.ForSystem("send-reminders", s_tenant, s_user).WithCorrelation(s_correlation);
        var redactors = new PseudonymisingRedactorProvider();
        using var provider = Build(redactors);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Test");

        Dictionary<string, object> tags;
        using (logger.BeginScope(new ExecutionContextLogValues(context, redactors)))
        {
            tags = Enrich(provider);
        }

        var expected = new ExecutionContextLogValues(context, redactors).ToDictionary(pair => pair.Key, pair => pair.Value);
        tags.Should().BeEquivalentTo(expected);
        tags.Should().ContainKeys("yaf.tenant_id", "yaf.principal", "yaf.initiator", "yaf.correlation_id", "yaf.origin");
    }

    [Fact]
    public void Enrich_OutsideAContext_AddsNothing()
    {
        using var provider = Build(new PseudonymisingRedactorProvider());
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Test");

        using (logger.BeginScope(new Dictionary<string, object?> { ["other"] = "value" }))
        {
            Enrich(provider).Should().BeEmpty();
        }

        Enrich(provider).Should().BeEmpty();
    }

    [Fact]
    [Control("S6")]
    public void Enrich_UserId_IsPseudonymised()
    {
        var context = FakeExecutionContext.ForUser(s_user, s_tenant);
        var redactors = new PseudonymisingRedactorProvider();
        using var provider = Build(redactors);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Test");

        Dictionary<string, object> tags;
        using (logger.BeginScope(new ExecutionContextLogValues(context, redactors)))
        {
            tags = Enrich(provider);
        }

        tags["yaf.principal"].Should().Be($"user:{PseudonymisingRedactor.Pseudonym(s_user.ToString())}");
        tags.Values.Should().NotContain(value => (value.ToString() ?? string.Empty).Contains(s_user.ToString(), StringComparison.Ordinal));
    }

    private static ServiceProvider Build(IRedactorProvider redactors)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton(redactors);
        return services.AddYafApplication(_ => { }).BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static Dictionary<string, object> Enrich(IServiceProvider provider)
    {
        var collector = new TagCollector();
        provider.GetServices<ILogEnricher>().OfType<ExecutionContextLogEnricher>().Should().ContainSingle().Subject.Enrich(collector);
        return collector.Tags;
    }

    private sealed class TagCollector : IEnrichmentTagCollector
    {
        public Dictionary<string, object> Tags { get; } = [];

        public void Add(string tagName, object tagValue) => Tags.Add(tagName, tagValue);
    }

    /// <summary>Redacts <c>Personal</c> values to a keyed-hash-like pseudonym and leaves every other value as it is.</summary>
    private sealed class PseudonymisingRedactorProvider : IRedactorProvider
    {
        private static readonly DataClassificationSet s_personal = new(YafTaxonomy.Personal);

        public Redactor GetRedactor(DataClassificationSet classifications) =>
            s_personal.Equals(classifications) ? new PseudonymisingRedactor() : NullRedactor.Instance;
    }

    private sealed class PseudonymisingRedactor : Redactor
    {
        public static string Pseudonym(string value) => $"p1:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16]}";

        public override int GetRedactedLength(ReadOnlySpan<char> input) => Pseudonym(input.ToString()).Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            var pseudonym = Pseudonym(source.ToString());
            pseudonym.AsSpan().CopyTo(destination);
            return pseudonym.Length;
        }
    }
}
