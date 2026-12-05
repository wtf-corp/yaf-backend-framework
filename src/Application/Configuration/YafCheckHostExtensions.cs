using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace YAF.Application.Configuration;

/// <summary>Checks a service's configuration without starting it, for <c>dotnet run -- --yaf-check</c> (10 §3).</summary>
public static class YafCheckHostExtensions
{
    /// <summary>
    /// Runs the startup validation the host runs when it starts: every options class registered through
    /// <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions{TOptions}"/>, every <see cref="IStartupCheck"/>, and every option
    /// registered with a plain <c>ValidateOnStart()</c>. No hosted service is started and nothing listens.
    /// </summary>
    /// <remarks>
    /// Each failure of the options and the startup checks is logged with its configuration key, never with a value. The app returns the code
    /// from <c>Main</c>: <c>if (args.Contains("--yaf-check")) return await app.RunYafChecksAndExitAsync();</c>.
    /// </remarks>
    /// <param name="host">The built host, not started.</param>
    /// <param name="ct">Cancels the checks.</param>
    /// <returns>0 when every check passed; 1 when any failed.</returns>
    public static async Task<int> RunYafChecksAndExitAsync(this IHost host, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        // Every IAsyncStartupValidator the host runs at start: YAF's runner and the built-in validator of ValidateOnStart() (research §4 of
        // specs/0020-configuration-observability). Each runs even after a failure, so that every failure is logged.
        var failed = false;
        foreach (var validator in host.Services.GetServices<IAsyncStartupValidator>())
        {
            failed |= !await PassesAsync(validator, ct).ConfigureAwait(false);
        }

        return failed ? 1 : 0;
    }

    private static async Task<bool> PassesAsync(IAsyncStartupValidator validator, CancellationToken ct)
    {
        try
        {
            await validator.ValidateAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (OptionsValidationException)
        {
            return false;
        }
        catch (AggregateException exception) when (exception.Flatten().InnerExceptions.All(inner => inner is OptionsValidationException))
        {
            return false;
        }
    }
}
