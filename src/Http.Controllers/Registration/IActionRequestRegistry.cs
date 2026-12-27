namespace YAF.Http.Controllers.Registration;

/// <summary>The requests the controller actions of one assembly dispatch, as the generator finds them in their <c>Send</c> calls.</summary>
/// <remarks>
/// Emitted by the generator; do not implement. The assembly names its registry in <see cref="YafControllerActionsAttribute"/>, and
/// <see cref="YafControllerServiceCollectionExtensions.AddYafControllers"/> reads it to derive each action's edge check from its request.
/// </remarks>
public interface IActionRequestRegistry
{
    /// <summary>Gives the type of the request that an action sends.</summary>
    /// <param name="controller">The type of the controller.</param>
    /// <param name="action">The name of the action's method.</param>
    /// <returns>The type of the request, or <see langword="null"/> when the action is not listed.</returns>
    Type? RequestOf(Type controller, string action);
}
