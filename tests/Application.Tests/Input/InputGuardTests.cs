using YAF.Application;
using YAF.Application.Input;
using YAF.Application.Pipeline;
using YAF.Core;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Input;

public sealed class InputGuardTests
{
    private object? _received;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ControlCharacter_FailsAtTheMembersTarget()
    {
        var result = await SendAsync(new RenameRoomCommand("Room\u0007A", "Main hall"));

        result.ShouldFailWith(InputErrors.InvalidCharacters);
        result.Errors.Should().ContainSingle().Which.Target.Should().Be("newName");
        _received.Should().BeNull();
    }

    [Fact]
    public async Task UnpairedSurrogate_Fails()
    {
        var result = await SendAsync(new RenameRoomCommand("Room A", "Main \uD83D hall"));

        result.ShouldFailWith(InputErrors.InvalidCharacters);
        result.Errors.Should().ContainSingle().Which.Target.Should().Be("description");
    }

    [Fact]
    public async Task TabCrLf_Pass()
    {
        var command = new RenameRoomCommand("Room\tA", "Line one\r\nLine two 😀");

        var result = await SendAsync(command);

        result.ShouldSucceed();
        _received.Should().BeSameAs(command);
    }

    [Fact]
    public async Task LessThanAndAmpersand_ReachTheHandlerUnchanged()
    {
        var command = new RenameRoomCommand("a < b & c > d", "<b>Tom & Jerry</b>");

        var result = await SendAsync(command);

        result.ShouldSucceed();
        _received.Should().BeEquivalentTo(new RenameRoomCommand("a < b & c > d", "<b>Tom & Jerry</b>"));
    }

    [Fact]
    public async Task NestedAndCollectionMembers_AreChecked()
    {
        var command = new PublishSessionCommand(
            new Venue("Hall\u0000"),
            [new Speaker("ada@example.test"), new Speaker("grace\u001B@example.test")],
            new Dictionary<string, string> { ["track"] = "Back\u007Fend" });

        var result = await SendAsync(command);

        result.Errors.Select(error => (error.Code, error.Target)).Should().Equal(
            (InputErrors.InvalidCharacters.Code, "venue.name"),
            (InputErrors.InvalidCharacters.Code, "speakers[1].email"),
            (InputErrors.InvalidCharacters.Code, "labels"));
    }

    [Fact]
    public async Task Query_IsNotChecked()
    {
        var query = new FindRoomQuery("Room\u0007A");

        var result = await new InputGuardMiddleware<FindRoomQuery, Result>().InvokeAsync(query, Handle(query), Ct);

        result.ShouldSucceed();
        _received.Should().BeSameAs(query);
    }

    [Fact]
    public async Task AnOptionalMemberNotSupplied_Passes()
    {
        var command = new ChangeRoomCommand(default, default);

        var result = await SendAsync(command);

        result.ShouldSucceed();
        _received.Should().BeSameAs(command);
    }

    [Fact]
    public async Task AnOptionalMemberWithAControlCharacter_FailsAtTheMembersTarget()
    {
        var result = await SendAsync(new ChangeRoomCommand("Room\u0007A", default));

        result.ShouldFailWith(InputErrors.InvalidCharacters);
        result.Errors.Should().ContainSingle().Which.Target.Should().Be("title");
        _received.Should().BeNull();
    }

    [Fact]
    public async Task AnOptionalMemberSuppliedAsNull_Passes()
    {
        var command = new ChangeRoomCommand("Room A", (string?)null);

        var result = await SendAsync(command);

        result.ShouldSucceed();
        _received.Should().BeSameAs(command);
    }

    private ValueTask<Result> SendAsync<TCommand>(TCommand command)
        where TCommand : ICommand<Result> =>
        new InputGuardMiddleware<TCommand, Result>().InvokeAsync(command, Handle(command), Ct);

    private RequestDelegate<Result> Handle(object request) => _ =>
    {
        _received = request;
        return ValueTask.FromResult(Result.Success());
    };

    private sealed record RenameRoomCommand(string NewName, string? Description) : ICommand<Result>;

    private sealed record ChangeRoomCommand(Optional<string> Title, Optional<string?> Description) : ICommand<Result>;

    private sealed record FindRoomQuery(string Name) : IQuery<Result>;

    private sealed record PublishSessionCommand(Venue Venue, IReadOnlyList<Speaker> Speakers, IReadOnlyDictionary<string, string> Labels)
        : ICommand<Result>;

    private sealed record Venue(string Name);

    private sealed record Speaker(string Email);
}
