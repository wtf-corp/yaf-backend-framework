using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YAF.Application.Configuration;

/// <summary>Registers an options class the one way YAF binds and validates options (ADR-0017, ADR-0038).</summary>
public static class YafOptionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TOptions"/>: binds it from <paramref name="section"/> of the host's configuration with the configuration
    /// binder, once at startup; validates it with its source-generated validator, the one class of <typeparamref name="TOptions"/>'s assembly
    /// marked <see cref="OptionsValidatorAttribute"/> that implements <see cref="IValidateOptions{TOptions}"/>; validates it when the host
    /// starts, together with every other class registered this way and every <see cref="IStartupCheck"/>; and records the registration as a
    /// <see cref="YafOptionsSection"/>. Calling it again for the same class registers nothing twice.
    /// </summary>
    /// <remarks>
    /// Without a registered <see cref="IConfiguration"/> nothing is bound and the defaults of <typeparamref name="TOptions"/> stand. A value that
    /// fails validation, or that the binder cannot convert, stops the start with one <see cref="OptionsValidationException"/> listing every
    /// failure of the options and the startup checks; a failure of the generated validator starts with the section and the member, such as
    /// <c>Outbox:BatchSize: …</c>, and one of the binder names the section without quoting the value.
    /// </remarks>
    /// <typeparam name="TOptions">The options class.</typeparam>
    /// <param name="services">The application's services.</param>
    /// <param name="section">The configuration section to bind, such as <c>Outbox</c> or <c>Authorization:PrivilegeCache</c>.</param>
    /// <param name="reloadable">Whether the class takes a changed configuration value while the process runs; recorded in the
    /// <see cref="YafOptionsSection"/>. When <see langword="true"/>, <see cref="IOptionsMonitor{TOptions}"/> builds the value again each time
    /// the configuration reloads; a reload that fails validation, or that the binder cannot convert, is logged with the failing keys, never
    /// the value, and rejected, and the previous value stays. Otherwise the value is fixed for the process.</param>
    /// <returns>The options builder of <typeparamref name="TOptions"/>, for hand-written cross-field checks.</returns>
    /// <exception cref="InvalidOperationException">The assembly of <typeparamref name="TOptions"/> has no generated validator for it, or more
    /// than one. The message names the class.</exception>
    public static OptionsBuilder<TOptions> AddYafOptions<TOptions>(this IServiceCollection services, string section, bool reloadable = false)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);

        var builder = new OptionsBuilder<TOptions>(services, Options.DefaultName);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(YafOptionsSection)
            && descriptor.ImplementationInstance is YafOptionsSection registered && registered.OptionsType == typeof(TOptions)))
        {
            return builder;
        }

        var validator = FindValidator<TOptions>();
        services.AddOptions<TOptions>();
        services.AddSingleton<IConfigureOptions<TOptions>>(provider =>
            new ConfigureNamedOptions<TOptions>(Options.DefaultName, options => provider.GetService<IConfiguration>()?.Bind(section, options)));
        services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IValidateOptions<TOptions>), validator));
        services.AddSingleton(new YafOptionsSection(typeof(TOptions), section, reloadable));
        StartupChecks.Register(services);
        if (reloadable)
        {
            services.AddSingleton<IOptionsMonitor<TOptions>>(provider => new LastValidOptionsMonitor<TOptions>(
                provider.GetRequiredService<IOptionsFactory<TOptions>>(),
                provider.GetService<IConfiguration>() is { } configuration ? configuration.GetReloadToken : null, section, provider.GetService<ILoggerFactory>()));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IAsyncStartupValidator, LastValidOptionsMonitor<TOptions>.Starter>());
        }

        return builder;
    }

    private static Type FindValidator<TOptions>()
        where TOptions : class
    {
        var validators = typeof(TOptions).Assembly.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && type.IsDefined(typeof(OptionsValidatorAttribute), inherit: false)
                && typeof(IValidateOptions<TOptions>).IsAssignableFrom(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToList();

        return validators.Count switch
        {
            1 => validators[0],
            0 => throw new InvalidOperationException(
                $"Options class '{typeof(TOptions).FullName}' has no generated validator: add an [OptionsValidator] partial class implementing " +
                $"IValidateOptions<{typeof(TOptions).Name}> to its assembly."),
            _ => throw new InvalidOperationException(
                $"Options class '{typeof(TOptions).FullName}' has {validators.Count} generated validators " +
                $"({string.Join(", ", validators.Select(type => type.FullName))}); keep one."),
        };
    }
}
