using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Core.Classification;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Http;

namespace Http.Tests.ProblemDetails;

// 12 §3: the problem-details argument filter. Http.Tests does not reference YAF.Infrastructure, so the host gets a test redaction policy
// (Secret masked, Personal replaced by a marker) instead of AddYafRedaction's.
public sealed class ProblemDetailsRedactionTests
{
    private const string PersonalMarker = "<personal>";

    private const string SecretValue = "s3cr3t-api-key";

    [Fact]
    public async Task ArgumentOfAPersonalType_IsRedacted()
    {
        var email = EmailAddress.Create("ada@example.org").Value;

        var (body, arguments) = await ProblemAsync(RedactionErrors.Refused.With(("Email", email)), AddTestRedactors);

        body.Should().NotContain("ada@example.org");
        arguments.GetProperty("Email").GetString().Should().Be(PersonalMarker);
    }

    [Fact]
    public async Task ArgumentOfAPrimitive_IsKept()
    {
        var (_, arguments) = await ProblemAsync(RedactionErrors.Refused.With(("Capacity", 40), ("Title", "Keynote")), AddTestRedactors);

        arguments.GetProperty("Capacity").GetInt32().Should().Be(40);
        arguments.GetProperty("Title").GetString().Should().Be("Keynote");
    }

    [Fact]
    public async Task ArgumentOfASecretType_IsMasked()
    {
        var (body, arguments) = await ProblemAsync(RedactionErrors.Refused.With(("Key", new ApiKey(SecretValue))), AddTestRedactors);

        body.Should().NotContain(SecretValue);
        arguments.GetProperty("Key").GetString().Should().Be("***");
    }

    [Fact]
    public async Task ArgumentOfAnUnclassifiedType_IsErased()
    {
        var (body, arguments) = await ProblemAsync(RedactionErrors.Refused.With(("Seat", new Seat("row 7, seat 12"))), AddTestRedactors);

        body.Should().NotContain("row 7");
        arguments.GetProperty("Seat").GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task NoRedactionPolicy_ErasesAClassifiedArgument()
    {
        var email = EmailAddress.Create("ada@example.org").Value;

        var (body, arguments) = await ProblemAsync(RedactionErrors.Refused.With(("Email", email), ("Capacity", 40)), AddApplication);

        body.Should().NotContain("ada@example.org");
        arguments.GetProperty("Email").GetString().Should().BeEmpty();
        arguments.GetProperty("Capacity").GetInt32().Should().Be(40);
    }

    // The test policy is registered first, as AddYafRedaction would be, so that AddYafApplication adds no erasing fallback.
    private static void AddTestRedactors(IServiceCollection services) => AddApplication(services.AddSingleton<IRedactorProvider>(new TestRedactors()));

    private static void AddApplication(IServiceCollection services) => services.AddYafApplication(static _ => { });

    private static async Task<(string Body, JsonElement Arguments)> ProblemAsync(Error error, Action<IServiceCollection> services)
    {
        var host = new HttpTestHost(
            app => app.MapGroup(string.Empty).AllowAnonymous().MapGet("/refused", (HttpContext context) => HttpResultMapper.ToResponse(error, context)),
            services);
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync().ConfigureAwait(true);
            using var response = await host.Client.GetAsync(new Uri("/refused", UriKind.Relative), TestContext.Current.CancellationToken)
                .ConfigureAwait(true);
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            var problem = JsonSerializer.Deserialize<JsonElement>(body);

            return (body, problem.GetProperty("errors")[0].GetProperty("arguments"));
        }
    }

    internal abstract class RedactionErrors : IErrorCatalog
    {
        public static readonly ErrorDescriptor Refused = Error.Conflict("The registration was refused.");
    }

    [SecretData]
    private sealed record ApiKey(string Value);

    private sealed record Seat(string Label);

    // Secret → "***", Personal → a marker, Public and Internal → as they are, anything else → erased, as the policy of 11 §3 maps them.
    private sealed class TestRedactors : IRedactorProvider
    {
        public Redactor GetRedactor(DataClassificationSet classifications) =>
            classifications.Equals(new DataClassificationSet(YafTaxonomy.Secret)) ? new Constant("***")
            : classifications.Equals(new DataClassificationSet(YafTaxonomy.Personal)) ? new Constant(PersonalMarker)
            : classifications.Equals(new DataClassificationSet(YafTaxonomy.Public))
                || classifications.Equals(new DataClassificationSet(YafTaxonomy.Internal)) ? NullRedactor.Instance
            : new Constant(string.Empty);
    }

    private sealed class Constant(string text) : Redactor
    {
        public override int GetRedactedLength(ReadOnlySpan<char> input) => text.Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            text.CopyTo(destination);
            return text.Length;
        }
    }
}
