using Application.Tests.Registration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Input;
using YAF.Core.Results;

namespace Application.Tests.Input;

public sealed class MarkupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RequestWithAMarkupMember_DoesNotStart()
    {
        using var host = BuildHost(typeof(WriteAbstractCommand));

        var start = () => host.StartAsync(Ct);

        await start.Should().ThrowAsync<OptionsValidationException>();
    }

    [Fact]
    public async Task Message_NamesRequestAndMember()
    {
        using var host = BuildHost(typeof(WriteAbstractCommand));

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*{typeof(WriteAbstractCommand).FullName}*Abstract*YAF.Markup.HtmlSanitizer*");
    }

    [Fact]
    public async Task NestedMarkupMember_DoesNotStart()
    {
        using var host = BuildHost(typeof(UpdateSpeakersCommand));

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*{typeof(UpdateSpeakersCommand).FullName}*Speakers.Bio*");
    }

    [Fact]
    public async Task MarkupParameterOfABaseRecord_DoesNotStart()
    {
        using var host = BuildHost(typeof(AddNoteCommand));

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*{typeof(AddNoteCommand).FullName}*member Body,*");
    }

    [Fact]
    public async Task OneTypeUnderTwoMembers_ReportsBoth()
    {
        using var host = BuildHost(typeof(InviteSpeakersCommand));

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage("*Guests.Bio*Host.Bio*");
    }

    [Fact]
    public async Task NoMarkupMember_Starts()
    {
        using var host = BuildHost(typeof(RenameRoomCommand));

        var start = () => host.StartAsync(Ct);

        await start.Should().NotThrowAsync();
        await host.StopAsync(Ct);
    }

    /// <summary>A host whose one registry declares and handles <paramref name="request"/>, so that only the markup check can refuse it.</summary>
    private static IHost BuildHost(Type request)
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddYafApplication(app => app.AddHandlers(typeof(MarkupTests).Assembly, new HandBuiltRegistry([request], [request])));
        return builder.Build();
    }

    // Only the types are read, so they are abstract.
    private abstract record WriteAbstractCommand(string Title, [Markup] string Abstract) : ICommand<Result>;

    private abstract record UpdateSpeakersCommand(IReadOnlyList<Speaker> Speakers) : ICommand<Result>;

    private abstract record Speaker(string Name)
    {
        [Markup]
        public string? Bio { get; init; }
    }

    private abstract record NoteBase([Markup] string Body);

    private abstract record AddNoteCommand(string Title, string Body) : NoteBase(Body), ICommand<Result>;

    private abstract record InviteSpeakersCommand(Speaker Host, IReadOnlyList<Speaker> Guests) : ICommand<Result>;

    private abstract record RenameRoomCommand(string NewName, Room Room) : ICommand<Result>;

    private abstract record Room(string Name, IReadOnlyList<string> Tags);
}
