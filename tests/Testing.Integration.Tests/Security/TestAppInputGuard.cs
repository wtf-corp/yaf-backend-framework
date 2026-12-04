using System.Collections.Concurrent;
using IntegrationTestApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The input guard suite on the test app (15 §5; 09 §7; plan 0018, T54). xUnit runs public classes only, and a public class cannot derive
// from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on a suite of its own, as
// TestAppTokenAttacks does. The test app has no command and no text column, so this factory adds a command and a query of this file to the
// app's pipeline, which keep the text in memory; the app's Program.cs puts the input guard in that pipeline.
[Trait("Category", "Docker")]
public sealed class TestAppInputGuard
{
    [Fact]
    public Task ControlCharacter_IsRefused() => RunAsync(suite => suite.ControlCharacterIsRefused());

    [Fact]
    public Task UnpairedSurrogate_IsRefused() => RunAsync(suite => suite.UnpairedSurrogateIsRefused());

    [Fact]
    public Task AngleBracketsAndAmpersand_ComeBackUnchanged() => RunAsync(suite => suite.AngleBracketsAndAmpersandComeBackUnchanged());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new Factory();
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Factory() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services
                .AddSingleton(new TextStore())
                .AddYafApplication(app => app.AddHandlersFrom<TestAppInputGuard>()));
        }
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : InputGuard<Program, TestAppContext>(factory)
    {
        protected override async ValueTask<IResult> CommandWith(IDispatcher dispatcher, string text, CancellationToken ct) =>
            await dispatcher.SendAsync(new SaveTextHandler.Command(text), ct).ConfigureAwait(false);

        protected override ValueTask<Result<string>> ReadBack(IDispatcher dispatcher, IResult stored, CancellationToken ct) =>
            dispatcher.SendAsync(new GetTextHandler.Query(((Result<Guid>)stored).Value), ct);
    }

    internal sealed class TextStore : ConcurrentDictionary<Guid, string>;

    // Only the generated handler registry creates the handlers, through dependency injection, which CA1812 does not see; each request is
    // nested in its handler, and creating the request shows the analyzer that the handler is used, as ArchiveSessionHandler in Http.Tests.
    internal sealed class SaveTextHandler(TextStore store) : IRequestHandler<SaveTextHandler.Command, Result<Guid>>
    {
        public ValueTask<Result<Guid>> HandleAsync(Command request, CancellationToken ct)
        {
            var id = Guid.CreateVersion7();
            store[id] = request.Text;
            return ValueTask.FromResult<Result<Guid>>(id);
        }

        [UserScoped]
        internal sealed record Command(string Text) : ICommand<Result<Guid>>;
    }

    internal sealed class GetTextHandler(TextStore store) : IRequestHandler<GetTextHandler.Query, Result<string>>
    {
        public ValueTask<Result<string>> HandleAsync(Query request, CancellationToken ct) =>
            ValueTask.FromResult<Result<string>>(store[request.Id]);

        [UserScoped]
        internal sealed record Query(Guid Id) : IQuery<Result<string>>;
    }
}
