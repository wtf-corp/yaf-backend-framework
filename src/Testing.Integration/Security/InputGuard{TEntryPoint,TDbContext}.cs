using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Input;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Persistence.EfCore;
using Xunit;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The input guard suite (<c>15</c> §5; <c>09</c> §7): a command whose text holds a control character or an unpaired surrogate is refused
/// with <see cref="InputErrors.InvalidCharacters"/>, and text with <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> is stored and read back
/// unchanged.
/// </summary>
/// <remarks>
/// The suite sends through the app's <see cref="IDispatcher"/>, not over HTTP, in a
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.SeedAsync"/> scope of a new user in a new tenant, so the app's own pipeline
/// runs: JSON cannot carry an unpaired surrogate to it. The read-back runs in a scope of its own, after the command's has ended.
/// The suite's user is new and holds no grant, and the pipeline checks the permission before the input: a command behind
/// <c>[RequiresPermission]</c> needs a factory whose privilege source grants that user the command's and the query's permissions, as
/// in the example.
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogInputGuard
/// {
///     [Fact]
///     public Task ControlCharacter_IsRefusedAsync() => RunAsync(suite => suite.ControlCharacterIsRefused());
///
///     // UnpairedSurrogateIsRefused and AngleBracketsAndAmpersandComeBackUnchanged likewise.
///
///     private static async Task RunAsync(Func&lt;Suite, Task&gt; check)
///     {
///         using var factory = new Factory();
///         await factory.InitializeAsync();
///         await check(new Suite(factory));
///     }
///
///     private sealed class Factory() : YafWebApplicationFactory&lt;Program, CatalogDbContext&gt;("catalog")
///     {
///         protected override void ConfigureWebHost(IWebHostBuilder builder)
///         {
///             base.ConfigureWebHost(builder);
///             builder.ConfigureTestServices(services => services.RemoveAll&lt;IPrivilegeSource&gt;().AddSingleton&lt;IPrivilegeSource&gt;(new Organisers()));
///         }
///     }
///
///     private sealed class Organisers : IPrivilegeSource
///     {
///         public ValueTask&lt;IReadOnlySet&lt;PermissionGrant&gt;&gt; GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
///             ValueTask.FromResult&lt;IReadOnlySet&lt;PermissionGrant&gt;&gt;(new HashSet&lt;PermissionGrant&gt; { new("sessions", "manage"), new("sessions", "view") });
///     }
///
///     private sealed class Suite(Factory factory) : InputGuard&lt;Program, CatalogDbContext&gt;(factory)
///     {
///         protected override async ValueTask&lt;IResult&gt; CommandWith(IDispatcher dispatcher, string text, CancellationToken ct) =>
///             await dispatcher.SendAsync(new CreateSessionCommand(text, 12, "talk", 0m, "EUR"), ct);
///
///         protected override async ValueTask&lt;Result&lt;string&gt;&gt; ReadBack(IDispatcher dispatcher, IResult stored, CancellationToken ct) =>
///             (await dispatcher.SendAsync(new GetSessionQuery(((Result&lt;CreateSessionResponse&gt;)stored).Value.Id), ct)).Map(session => session.Title);
///     }
/// }
/// </code>
/// </example>
public abstract class InputGuard<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the commands are sent to.</param>
    protected InputGuard(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>Sends a command of the app that stores <paramref name="text"/>, unchanged, in a string member.</summary>
    /// <param name="dispatcher">The app's dispatcher, in a scope with the suite's tenant and user.</param>
    /// <param name="text">The text to store.</param>
    /// <param name="ct">Cancels the command.</param>
    /// <returns>The command's result, which <see cref="ReadBack"/> is given.</returns>
    protected abstract ValueTask<IResult> CommandWith(IDispatcher dispatcher, string text, CancellationToken ct);

    /// <summary>Sends a query of the app that returns the text a successful <see cref="CommandWith"/> stored.</summary>
    /// <param name="dispatcher">The app's dispatcher, in a new scope with the same tenant and user.</param>
    /// <param name="stored">The result of <see cref="CommandWith"/>, a success.</param>
    /// <param name="ct">Cancels the query.</param>
    /// <returns>The stored text.</returns>
    protected abstract ValueTask<Result<string>> ReadBack(IDispatcher dispatcher, IResult stored, CancellationToken ct);

    /// <summary>Text with a control character other than tab, carriage return and line feed is refused.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ControlCharacterIsRefused() => RefusedAsync("a\u0007b", "a control character");

    /// <summary>Text with an unpaired surrogate is refused.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task UnpairedSurrogateIsRefused() => RefusedAsync("a\uD800b", "an unpaired surrogate");

    /// <summary>Text with <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> is stored and read back unchanged.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AngleBracketsAndAmpersandComeBackUnchanged() => ComesBackUnchangedAsync("<b>Q&A</b> & a < b > c");

    // Sends the command with text, requires a success, and reads the text back in a new scope.
    private async Task ComesBackUnchangedAsync(string text)
    {
        var ct = TestContext.Current.CancellationToken;
        var (tenant, actor) = (_factory.NewTenant(), Principal.User(UserId.New()));
        IResult? stored = null;
        await _factory.SeedAsync(tenant, actor, async services =>
            stored = await CommandWith(services.GetRequiredService<IDispatcher>(), text, ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (stored is not { IsSuccess: true })
        {
            throw new YafAssertionException($"Expected the command with {text} to succeed, got {Codes(stored)}.");
        }

        var read = default(Result<string>);
        await _factory.SeedAsync(tenant, actor, async services =>
            read = await ReadBack(services.GetRequiredService<IDispatcher>(), stored, ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (!read.IsSuccess || !string.Equals(read.Value, text, StringComparison.Ordinal))
        {
            throw new YafAssertionException(
                $"Expected {text} to come back unchanged, got {(read.IsSuccess ? read.Value : Codes(read))}.");
        }
    }

    // Sends the command with text and requires a failure whose every error is the input guard's.
    private async Task RefusedAsync(string text, string what)
    {
        var ct = TestContext.Current.CancellationToken;
        IResult? result = null;
        await _factory.SeedAsync(_factory.NewTenant(), Principal.User(UserId.New()), async services =>
            result = await CommandWith(services.GetRequiredService<IDispatcher>(), text, ct).ConfigureAwait(false)).ConfigureAwait(false);
        var code = InputErrors.InvalidCharacters.Code;
        if (result is null || result.IsSuccess || result.Errors.Any(error => error.Code != code))
        {
            throw new YafAssertionException($"Expected a command with {what} to be refused with {code}, got {Codes(result)}.");
        }
    }

    private static string Codes(IResult? result) => result switch
    {
        null => "no result",
        { IsSuccess: true } => "a success",
        _ => string.Join(", ", result.Errors.Select(error => error.Code)),
    };
}
