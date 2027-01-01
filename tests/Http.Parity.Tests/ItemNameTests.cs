using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ParityApp;
using ParityApp.Controllers;
using ParityApp.MinimalApis;
using YAF.Core.Ids;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;
using YAF.Testing.Integration.Http;

namespace Http.Parity.Tests;

// The parity application's own rule for an item's name, on both hosts: a name its column cannot hold is the item's validation error, never a
// failure of the database (08 §2; plan 0041, T28).
[Trait("Category", "Docker")]
public sealed class ItemNameTests
{
    private const string Controllers = "controllers";
    private const string MinimalApis = "minimal APIs";

    private static readonly string s_longest = new('n', 200);
    private static readonly string s_tooLong = new('n', 201);
    private static readonly Answer s_nameRequired = new(HttpStatusCode.BadRequest, "parity.item.name_required", "name");
    private static readonly Answer s_nameTooLong = new(HttpStatusCode.BadRequest, "parity.item.name_too_long", "name");

    [Theory]
    [InlineData(Controllers)]
    [InlineData(MinimalApis)]
    public async Task CreateWithANameOver200Characters_Is400(string host) =>
        Assert.Equal(s_nameTooLong, await RunAsync(host, client => CreateAsync(client, s_tooLong)));

    [Theory]
    [InlineData(Controllers)]
    [InlineData(MinimalApis)]
    public async Task CreateWithANameOf200Characters_Is201(string host) =>
        Assert.Equal(new Answer(HttpStatusCode.Created, null, null), await RunAsync(host, client => CreateAsync(client, s_longest)));

    [Theory]
    [InlineData(Controllers)]
    [InlineData(MinimalApis)]
    public async Task CreateWithAnEmptyName_Is400(string host) =>
        Assert.Equal(s_nameRequired, await RunAsync(host, client => CreateAsync(client, "")));

    [Theory]
    [InlineData(Controllers)]
    [InlineData(MinimalApis)]
    public async Task PatchWithANullName_Is400(string host) =>
        Assert.Equal(s_nameRequired, await RunAsync(host, client => ChangeAsync(client, HttpMethod.Patch, null)));

    [Theory]
    [InlineData(Controllers)]
    [InlineData(MinimalApis)]
    public async Task PatchWithANameOver200Characters_Is400(string host) =>
        Assert.Equal(s_nameTooLong, await RunAsync(host, client => ChangeAsync(client, HttpMethod.Patch, s_tooLong)));

    [Theory]
    [InlineData(Controllers)]
    [InlineData(MinimalApis)]
    public async Task ReplaceWithANameOver200Characters_Is400(string host) =>
        Assert.Equal(s_nameTooLong, await RunAsync(host, client => ChangeAsync(client, HttpMethod.Put, s_tooLong)));

    [Theory]
    [InlineData(Controllers)]
    [InlineData(MinimalApis)]
    public async Task SubmitWithANameOver200Characters_Is400(string host) =>
        Assert.Equal(s_nameTooLong, await RunAsync(host, client =>
            SendAsync(client, HttpMethod.Post, HttpParityRoutes.Submissions, s_tooLong, ("Idempotency-Key", Guid.NewGuid().ToString()))));

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, string name) =>
        SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, name);

    // Creates an item and sends the change of its name under its current tag.
    private static async Task<HttpResponseMessage> ChangeAsync(HttpClient client, HttpMethod method, string? name)
    {
        using var created = await CreateAsync(client, "Parity item 0601").ConfigureAwait(true);
        using var read = await client.GetAsync(created.Headers.Location, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return await SendAsync(client, method, created.Headers.Location!.ToString(), name, ("If-Match", read.Headers.ETag!.ToString())).ConfigureAwait(true);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string? name, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.RelativeOrAbsolute));
        request.Content = new StringContent(new JsonObject { ["name"] = name }.ToJsonString(), Encoding.UTF8, "application/json");
        foreach (var header in headers)
        {
            request.Headers.Add(header.Name, header.Value);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    private static Task<Answer> RunAsync(string host, Func<HttpClient, Task<HttpResponseMessage>> send) =>
        host == Controllers ? RunAsync<ControllersHost>(send) : RunAsync<MinimalApisHost>(send);

    // Sends the request to a host of its own, as a new user in a new tenant; a caller needs a grant to work in its tenant (09 §4).
    private static async Task<Answer> RunAsync<THost>(Func<HttpClient, Task<HttpResponseMessage>> send)
        where THost : class
    {
        using var host = new YafWebApplicationFactory<THost, ParityContext>(ParityServices.ConnectionName);
        await host.InitializeAsync().ConfigureAwait(true);
        var (user, tenant) = (UserId.New(), host.NewTenant());
        host.Auth.User(user).InTenant(tenant).With(ParityCapabilities.Items["approve"]);
        using var client = host.CreateClient().As(user, tenant);
        using var response = await send(client).ConfigureAwait(true);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(true));
        return new Answer(response.StatusCode, body?["code"]?.GetValue<string>(), body?["errors"]?[0]?["target"]?.GetValue<string>());
    }

    // What a host answered: the status, and the code and target of the error when it refused.
    private sealed record Answer(HttpStatusCode Status, string? Code, string? Target);
}
