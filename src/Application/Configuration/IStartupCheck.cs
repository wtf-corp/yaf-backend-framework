namespace YAF.Application.Configuration;

/// <summary>
/// A check that runs once before the host starts, after the options are bound, for what an options validator cannot see: a value that
/// needs I/O to judge, such as a reachable system or a usable key. Register it with
/// <c>services.AddSingleton&lt;IStartupCheck, MyCheck&gt;()</c>.
/// </summary>
/// <remarks>Every check runs before any hosted service starts, with the validation of the options registered through <c>AddYafOptions</c>.
/// Any failure stops the start with one <see cref="Microsoft.Extensions.Options.OptionsValidationException"/> listing every failure; a check
/// that throws counts as failed.</remarks>
public interface IStartupCheck
{
    /// <summary>Gets the name that leads the check's failure, such as <c>venue-reachable</c>.</summary>
    string Name { get; }

    /// <summary>Runs the check.</summary>
    /// <param name="ct">Cancelled when the start is cancelled.</param>
    /// <returns><see cref="StartupCheckResult.Ok"/>, or a failure that says what is wrong and which configuration key to change.</returns>
    ValueTask<StartupCheckResult> RunAsync(CancellationToken ct);
}
