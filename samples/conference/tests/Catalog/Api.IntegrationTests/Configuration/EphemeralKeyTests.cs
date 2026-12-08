using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Configuration;

// The catalog's appsettings.Development.json sets Encryption:AllowEphemeralKey (05 §6, keys; plan 0023, T62): in Development, a ring with
// no current key gets a random key for the process, with warning 5004, instead of failing the start. The test starts a second host on the
// collection's database without the keys the factory generates, so no ring has a key, and adds a speaker, whose contact data the
// ephemeral key encrypts.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class EphemeralKeyTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly UserId _organiser = UserId.New();

    [Fact]
    public async Task Development_WithoutRingKeys_StartsWithAnEphemeralKeyAsync()
    {
        app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
        using var host = app.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(WithoutRingKeys));
        using var client = host.CreateClient().As(_organiser, _tenant);

        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Ephemeral", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        var session = (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
        using var speaker = await client.PostAsJsonAsync(
                new Uri($"/api/v1/sessions/{session}/speakers", UriKind.Relative),
                new { Email = SyntheticData.Email(1, "speaker"), GivenName = "Ada", FamilyName = "Lovelace" },
                _ct)
            .ConfigureAwait(true);

        speaker.StatusCode.Should().Be(HttpStatusCode.Created);
        host.Services.GetFakeLogCollector().GetSnapshot().Should().ContainSingle(record =>
                record.Id.Id == TelemetryCatalog.EphemeralKeyGenerated && record.Message.StartsWith("Encryption:Current:encryption ", StringComparison.Ordinal))
            .Which.Level.Should().Be(LogLevel.Warning);
    }

    // Removes the in-memory sources that hold Encryption:Keys or Encryption:Current, which only the factory's generated keys do.
    private static void WithoutRingKeys(WebHostBuilderContext context, IConfigurationBuilder configuration)
    {
        foreach (var source in configuration.Sources.OfType<MemoryConfigurationSource>()
            .Where(source => source.InitialData?.Any(setting => setting.Key.StartsWith("Encryption:", StringComparison.Ordinal)) == true)
            .ToList())
        {
            configuration.Sources.Remove(source);
        }
    }
}
