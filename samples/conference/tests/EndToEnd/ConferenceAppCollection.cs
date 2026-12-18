using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using YAF.Core.Ids;

namespace YAF.Samples.Conference.EndToEnd.Tests;

// The sample under its AppHost, started once for the collection (15 §2; plan 0028, T28): PostgreSQL, RabbitMQ, both migrators and both APIs
// on the RabbitMQ transport, as `dotnet run` starts them. Until M13's development issuer, the AppHost gives both APIs the key of the
// issuer dotnet-user-jwts and the grants under DevelopmentPrivileges from its configuration (Q10 (a)); here that is a key generated for
// the run and two organisers, each with the grants of Catalog and Registrations in a tenant of their own, and in a third tenant an organiser
// and a registrar of the registration flow. The class is the collection's
// definition and its fixture in one, as CatalogApiHost is; its name may not end in Collection (CA1711). The declared section of
// .editorconfig exempts it from CA1515 (plan 0028, T28).
[CollectionDefinition]
public sealed class ConferenceApp : ICollectionFixture<ConferenceApp>, IAsyncLifetime
{
    /// <summary>The subject of the organiser who publishes a session and reads Registrations' summary of it.</summary>
    public const string SummaryOrganiser = "summary-organiser";

    /// <summary>The subject of the organiser who publishes a session for the public programme.</summary>
    public const string ProgrammeOrganiser = "programme-organiser";

    /// <summary>The subject of the organiser who publishes the sessions of the registration flow.</summary>
    public const string FlowOrganiser = "flow-organiser";

    /// <summary>The subject of the registrar who registers attendees for those sessions, submits their registrations and reads them.</summary>
    public const string Registrar = "registrar";

    /// <summary>Catalog: the audience of its tokens; its API is the AppHost's resource <c>catalog-api</c>.</summary>
    public const string Catalog = "catalog";

    /// <summary>Registrations: the audience of its tokens; its API is the AppHost's resource <c>registrations-api</c>.</summary>
    public const string Registrations = "registrations";

    // The issuer dotnet user-jwts signs for, the only one the APIs trust in Development with a key of this section (09 §3).
    private const string Issuer = "dotnet-user-jwts";
    private const string Bearer = "Authentication:Schemes:Bearer";

    // A first pull of the PostgreSQL and RabbitMQ images and both migrations fit in this; a healthy start takes well under a minute.
    private static readonly TimeSpan s_startTimeout = TimeSpan.FromMinutes(10);

    private static readonly JsonWebTokenHandler s_tokens = new();

    // An organiser's grants: Catalog's sessions, which it manages and publishes, and Registrations' summaries of them, which it reads.
    private static readonly string[] s_organiser = ["sessions.manage", "sessions.publish", "sessions.view"];

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private DistributedApplication? _app;

    /// <summary>The tenant in which <see cref="SummaryOrganiser"/> holds the grants.</summary>
    public TenantId SummaryTenant { get; } = TenantId.New();

    /// <summary>The tenant in which <see cref="ProgrammeOrganiser"/> holds the grants.</summary>
    public TenantId ProgrammeTenant { get; } = TenantId.New();

    /// <summary>The tenant in which <see cref="FlowOrganiser"/> and <see cref="Registrar"/> hold the grants.</summary>
    public TenantId FlowTenant { get; } = TenantId.New();

    private DistributedApplication App => _app ?? throw new InvalidOperationException("The AppHost has not started.");

    public async ValueTask InitializeAsync()
    {
        using var timeout = new CancellationTokenSource(s_startTimeout);
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Conference_AppHost>(Arguments(), timeout.Token)
            .ConfigureAwait(false);
        _app = await builder.BuildAsync(timeout.Token).ConfigureAwait(false);
        await _app.StartAsync(timeout.Token).ConfigureAwait(false);
        await _app.ResourceNotifications.WaitForResourceHealthyAsync($"{Catalog}-api", timeout.Token).ConfigureAwait(false);
        await _app.ResourceNotifications.WaitForResourceHealthyAsync($"{Registrations}-api", timeout.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A client of the API of <paramref name="service"/> (<see cref="Catalog"/> or <see cref="Registrations"/>) that names
    /// <paramref name="tenant"/> in the header <c>X-Tenant-Id</c> and, when <paramref name="token"/> is given, sends it as the bearer
    /// token.
    /// </summary>
    public HttpClient CreateClient(string service, TenantId tenant, string? token = null)
    {
        var client = App.CreateHttpClient($"{service}-api");
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenant.Value.ToString());
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    /// <summary>A token of <paramref name="subject"/> for <paramref name="audience"/>, signed with the key the AppHost was given.</summary>
    public string TokenFor(string subject, string audience) => CreateToken(subject, audience, _key);

    /// <summary>
    /// A token as dotnet user-jwts creates it (HS256, issuer <c>dotnet-user-jwts</c>), valid for an hour and signed with
    /// <paramref name="key"/>.
    /// </summary>
    public static string CreateToken(string subject, string audience, byte[] key)
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        return s_tokens.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject },
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddHours(1),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256),
        });
    }

    // The AppHost's configuration, given as its command line: the key and both audiences of the issuer, and the grants of every subject.
    private string[] Arguments() =>
    [
        $"{Bearer}:SigningKeys:0:Issuer={Issuer}",
        $"{Bearer}:SigningKeys:0:Value={Convert.ToBase64String(_key)}",
        $"{Bearer}:ValidAudiences:0={Catalog}",
        $"{Bearer}:ValidAudiences:1={Registrations}",
        .. Grants(SummaryOrganiser, SummaryTenant, s_organiser),
        .. Grants(ProgrammeOrganiser, ProgrammeTenant, s_organiser),
        .. Grants(FlowOrganiser, FlowTenant, s_organiser),
        .. Grants(Registrar, FlowTenant, ["attendees.manage", "registrations.submit", "registrations.view", "sessions.view"]),
    ];

    private static string[] Grants(string subject, TenantId tenant, string[] permissions)
    {
        var grants = $"DevelopmentPrivileges:{UserIdOf(subject).Value}:{tenant.Value}";
        return [.. permissions.Select((permission, index) => $"{grants}:{index}={permission}")];
    }

    // The user id the APIs derive from the token's issuer and subject, by the layout 09 §3 fixes and the article Authentication describes
    // ("The user id"): a UUID version 8 over SHA-256 of YAF's namespace, the issuer's UTF-8 length (four bytes, big-endian), the issuer and
    // the subject. The grants are keyed by it; were it wrong, every authenticated request here would be refused with 403.
    private static UserId UserIdOf(string subject)
    {
        ReadOnlySpan<byte> space = [0xB4, 0xE8, 0xC8, 0x73, 0xAF, 0xF3, 0x5A, 0x47, 0xF3, 0x22, 0xD3, 0x4B, 0xE2, 0xA0, 0x42, 0x06];
        var issuer = Encoding.UTF8.GetBytes(Issuer);
        var input = new byte[space.Length + sizeof(int) + issuer.Length + Encoding.UTF8.GetByteCount(subject)];
        space.CopyTo(input);
        BinaryPrimitives.WriteInt32BigEndian(input.AsSpan(space.Length), issuer.Length);
        issuer.CopyTo(input, space.Length + sizeof(int));
        Encoding.UTF8.GetBytes(subject, input.AsSpan(space.Length + sizeof(int) + issuer.Length));
        var id = SHA256.HashData(input).AsSpan(0, 16);
        id[6] = (byte)((id[6] & 0x0F) | 0x80);
        id[8] = (byte)((id[8] & 0x3F) | 0x80);
        return UserId.From(new Guid(id, bigEndian: true));
    }
}
