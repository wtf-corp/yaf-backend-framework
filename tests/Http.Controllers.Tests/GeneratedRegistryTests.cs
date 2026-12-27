using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Http.Authorization;
using YAF.Http.Controllers;
using YAF.Http.Controllers.Registration;

namespace Http.Controllers.Tests;

// 08 §2: the generator of YAF.Analyzers writes this assembly's controller action registry, and the convention of AddYafControllers reads
// it to give an action the edge metadata of the request its Send call sends.
public sealed class GeneratedRegistryTests
{
    [Fact]
    public async Task TheConvention_ReadsTheGeneratedRegistry()
    {
        var attribute = typeof(GeneratedRegistryTests).Assembly.GetCustomAttribute<YafControllerActionsAttribute>();
        attribute.Should().NotBeNull("the generator emits [assembly: YafControllerActions(...)]");
        var registry = (IActionRequestRegistry)Activator.CreateInstance(attribute!.Registry)!;
        var action = Action(nameof(SpeakersController.Archive));

        new DispatchedRequestConvention().Apply(action);
        var dispatcher = new RecordingDispatcher();
        var controller = new SpeakersController(dispatcher) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        await controller.Archive(TestContext.Current.CancellationToken);

        dispatcher.Sent.Should().ContainSingle().Which.Should().BeOfType<ArchiveSpeakerCommand>("the registry names the request the action sends");
        registry.RequestOf(typeof(SpeakersController), nameof(SpeakersController.Archive)).Should().Be<ArchiveSpeakerCommand>();
        action.Selectors.Single().EndpointMetadata.Should().Equal(DispatchedRequestMetadata.For(typeof(ArchiveSpeakerCommand)));
    }

    // The application model MVC builds for an action of SpeakersController, with one selector.
    private static ActionModel Action(string name)
    {
        var method = typeof(SpeakersController).GetMethod(name)!;
        var action = new ActionModel(method, [])
        {
            Controller = new ControllerModel(typeof(SpeakersController).GetTypeInfo(), []),
        };
        action.Selectors.Add(new SelectorModel());
        return action;
    }

    internal sealed class SpeakersController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpPost("speakers/archive")]
        public Task<IActionResult> Archive(CancellationToken ct) => Send(new ArchiveSpeakerCommand(), ct);
    }

    private sealed class RecordingDispatcher : IDispatcher
    {
        public List<object> Sent { get; } = [];

        public ValueTask<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken ct = default)
        {
            Sent.Add(request);
            return ValueTask.FromResult((TResult)(object)Result.Success());
        }

        public IAsyncEnumerable<TItem> StreamAsync<TItem>(IStreamQuery<TItem> query, CancellationToken ct = default) => throw new NotSupportedException();
    }

    // A permission of the catalogue that EdgeAuthorizationTests declares.
    [RequiresPermission("sessions", "delete")]
    internal sealed record ArchiveSpeakerCommand : ICommand<Result>;
}
