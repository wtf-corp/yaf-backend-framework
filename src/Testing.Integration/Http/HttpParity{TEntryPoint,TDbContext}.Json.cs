using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace YAF.Testing.Integration.Http;

// The cases of request JSON and input (08 §7 item 1; 08 §3 JSON and Update).
public abstract partial class HttpParity<TEntryPoint, TDbContext>
{
    private const string Malformed = "core.request.malformed";

    /// <summary>A body that is not JSON is <c>400</c> with <c>core.request.malformed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task MalformedJsonIsMalformedRequest() => ExpectMalformedAsync("""{"name":"Parity item 0101",""");

    /// <summary>A body with a member the request does not have is <c>400</c> with <c>core.request.malformed</c>
    /// (<c>JsonUnmappedMemberHandling.Disallow</c> on requests, <c>08</c> §3).</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AnUnknownMemberIsMalformed() => ExpectMalformedAsync("""{"name":"Parity item 0102","colour":"red"}""");

    /// <summary>A body that names one member twice is <c>400</c> with <c>core.request.malformed</c> (<c>08</c> §3).</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ADuplicatePropertyIsMalformed() => ExpectMalformedAsync("""{"name":"Parity item 0103","name":"Parity item 0104"}""");

    /// <summary>A string with a control character is <c>400</c> with <c>core.input.invalid_characters</c> naming its member, and nothing
    /// is stored: the caller's tenant then lists no item. The text is refused, not rewritten.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AControlCharacterIsInvalidCharactersAndNothingIsStored() => AControlCharacterIsInvalidCharactersAndNothingIsStoredAsync();

    private async Task AControlCharacterIsInvalidCharactersAndNothingIsStoredAsync()
    {
        using var client = NewCaller();
        var json = new JsonObject { ["name"] = "Parity\u0007item 0105", ["description"] = null }.ToJsonString();

        using var response = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, json).ConfigureAwait(false);

        await ExpectProblemAsync(
            response, $"POST {HttpParityRoutes.Items}", HttpStatusCode.BadRequest, HttpParityRoutes.Items, ("core.input.invalid_characters", "name"))
            .ConfigureAwait(false);
        using var list = await SendAsync(client, HttpMethod.Get, HttpParityRoutes.Items).ConfigureAwait(false);
        var request = $"GET {HttpParityRoutes.Items} after the refused POST";
        var items = (await BodyAsync(list, request, HttpStatusCode.OK, Json).ConfigureAwait(false))?["items"] as JsonArray;
        if (items is not { Count: 0 })
        {
            throw new YafAssertionException($"{request}: expected no item, got {items?.ToJsonString() ?? "no items"}.");
        }
    }

    /// <summary>Text with <c>&lt;</c> and <c>&amp;</c> is stored and returned unchanged, neither escaped nor stripped.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task LessThanAndAmpersandAreStoredAndReturnedUnchanged() => LessThanAndAmpersandAreStoredAndReturnedUnchangedAsync();

    private async Task LessThanAndAmpersandAreStoredAndReturnedUnchangedAsync()
    {
        using var client = NewCaller();
        const string Name = "Parity <item> & 0106";
        const string Description = "a < b && c > d; <script>&amp;</script>";
        var id = await CreateAsync(client, Name, Description).ConfigureAwait(false);

        var (name, description) = await NameAndDescriptionAsync(client, id).ConfigureAwait(false);

        if (name != Name || description != Description)
        {
            throw new YafAssertionException(
                $"GET {HttpParityRoutes.ItemOf(id)}: expected the name '{Name}' and the description '{Description}' unchanged, got '{name}' " +
                $"and '{description}'.");
        }
    }

    /// <summary><c>PATCH /items/{id}</c> with a JSON Merge Patch is <c>204</c> and changes only the members it gives: a left-out member
    /// keeps its value, and <see langword="null"/> clears one (<c>08</c> §3 Update).</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AMergePatchChangesOnlyTheGivenMembers() => AMergePatchChangesOnlyTheGivenMembersAsync();

    private async Task AMergePatchChangesOnlyTheGivenMembersAsync()
    {
        using var client = NewCaller();
        var id = await CreateAsync(client, "Parity item 0107", "Patched by the suite.").ConfigureAwait(false);
        var path = HttpParityRoutes.ItemOf(id);

        using (var rename = await SendAsync(client, HttpMethod.Patch, path, """{"name":"Parity item 0108"}""").ConfigureAwait(false))
        {
            await ExpectNoContentAsync(rename, $"PATCH {path} with a name").ConfigureAwait(false);
        }

        await ExpectItemAsync(client, id, "Parity item 0108", "Patched by the suite.", "after a PATCH with a name").ConfigureAwait(false);

        using (var clear = await SendAsync(client, HttpMethod.Patch, path, """{"description":null}""").ConfigureAwait(false))
        {
            await ExpectNoContentAsync(clear, $"PATCH {path} with a null description").ConfigureAwait(false);
        }

        await ExpectItemAsync(client, id, "Parity item 0108", null, "after a PATCH with a null description").ConfigureAwait(false);
    }

    // Sends the body to POST /items and requires 400 with core.request.malformed, without a target.
    private async Task ExpectMalformedAsync(string json)
    {
        using var client = NewCaller();

        using var response = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, json).ConfigureAwait(false);

        await ExpectProblemAsync(response, $"POST {HttpParityRoutes.Items} with {json}", HttpStatusCode.BadRequest, HttpParityRoutes.Items, (Malformed, null))
            .ConfigureAwait(false);
    }

    private static async Task ExpectItemAsync(HttpClient client, string id, string name, string? description, string when)
    {
        var actual = await NameAndDescriptionAsync(client, id).ConfigureAwait(false);
        if (actual != (name, description))
        {
            throw new YafAssertionException(
                $"GET {HttpParityRoutes.ItemOf(id)} {when}: expected the name '{name}' and the description '{description ?? "null"}', got " +
                $"'{actual.Name}' and '{actual.Description ?? "null"}'.");
        }
    }

    // The name and the description of the item, as its GET returns them.
    private static async Task<(string? Name, string? Description)> NameAndDescriptionAsync(HttpClient client, string id)
    {
        var path = HttpParityRoutes.ItemOf(id);
        using var response = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);
        var body = await BodyAsync(response, $"GET {path}", HttpStatusCode.OK, Json).ConfigureAwait(false);
        return (body?["name"]?.GetValue<string>(), body?["description"]?.GetValue<string>());
    }
}
