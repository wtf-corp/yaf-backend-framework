namespace YAF.Application.Configuration;

/// <summary>The outcome of an <see cref="IStartupCheck"/>: success, or a failure with its message and the configuration key to change.</summary>
public sealed class StartupCheckResult
{
    private static readonly StartupCheckResult s_ok = new(isSuccess: true, message: null, configurationKey: null);

    private StartupCheckResult(bool isSuccess, string? message, string? configurationKey)
    {
        IsSuccess = isSuccess;
        Message = message;
        ConfigurationKey = configurationKey;
    }

    /// <summary>Gets a value indicating whether the check passed.</summary>
    public bool IsSuccess { get; }

    /// <summary>Gets what is wrong; <see langword="null"/> when the check passed.</summary>
    public string? Message { get; }

    /// <summary>Gets the configuration key to change, such as <c>Catalog:Venue:Url</c>; <see langword="null"/> when none applies.</summary>
    public string? ConfigurationKey { get; }

    /// <summary>Creates the result of a check that passed.</summary>
    /// <returns>A successful result.</returns>
    public static StartupCheckResult Ok() => s_ok;

    /// <summary>Creates the result of a check that failed.</summary>
    /// <param name="message">What is wrong and what to do about it. It is part of the start's exception, so it must quote no
    /// configuration value.</param>
    /// <param name="configurationKey">The configuration key to change, if one applies. It is logged with the failure.</param>
    /// <returns>A failed result.</returns>
    /// <exception cref="ArgumentException"><paramref name="message"/> is empty or white space.</exception>
    public static StartupCheckResult Failed(string message, string? configurationKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new StartupCheckResult(isSuccess: false, message, configurationKey);
    }
}
