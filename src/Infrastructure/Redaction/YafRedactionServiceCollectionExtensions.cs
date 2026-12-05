using System.Security.Cryptography;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Telemetry;
using YAF.Core.Classification;

namespace YAF.Infrastructure.Redaction;

/// <summary>Registers YAF's one redaction policy for every sink (<c>11</c> §3; <c>12</c> §3).</summary>
public static partial class YafRedactionServiceCollectionExtensions
{
    private const string Section = "Redaction:Hmac";
    private const string KeyKey = Section + ":Key";

    /// <summary>
    /// Registers YAF's redaction policy as the <see cref="IRedactorProvider"/> and enables redaction in logging, so that a classified
    /// parameter of a generated log method, a span attribute set through <see cref="YafActivity"/> and every other sink that asks the provider
    /// writes the value as its classification says: <c>[SecretData]</c> as <c>***</c>, <c>[SensitivePersonalData]</c> erased,
    /// <c>[PersonalData]</c> as <c>&lt;key id&gt;:&lt;base64 hash&gt;</c> (HMAC-SHA256 with the key of <see cref="RedactionOptions"/>),
    /// <c>[PublicData]</c> and <c>[InternalData]</c> as they are, and any other classification, an unknown or foreign one or a combination
    /// included, erased. It replaces the erasing fallback of <c>AddYafApplication</c>; a provider of the host's own is kept. It also registers
    /// an <see cref="IRedactingFormatter"/> that writes an object as JSON through the same provider. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It registers <see cref="RedactionOptions"/> through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the
    /// section <c>Redaction:Hmac</c>. A key that is not base64 of at least 44 characters, or a key without <c>Redaction:Hmac:KeyId</c>, fails
    /// startup naming the key.
    /// </para>
    /// <para>
    /// Outside Development a host without <c>Redaction:Hmac:Key</c> does not start. In Development a key is generated for the process and a
    /// startup warning (event <c>RedactionKeyGenerated</c>) says so; its hashes do not correlate with those of another process. In a container
    /// without an <see cref="IHostEnvironment"/> and without a key, a <c>[PersonalData]</c> value is erased instead of hashed.
    /// </para>
    /// <para><c>AddYafInfrastructure</c> calls it.</para>
    /// </remarks>
    /// <param name="services">The application's services.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafRedaction();
    /// // appsettings: "Redaction": { "Hmac": { "KeyId": 1 } }, and Redaction:Hmac:Key from the secret store
    /// </code>
    /// </example>
    public static IServiceCollection AddYafRedaction(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RedactionPolicy)))
        {
            return services;
        }

        services.AddLogging(logging => logging.EnableRedaction());
        services.AddYafOptions<RedactionOptions>(Section)
            .Validate(static options => options.Key is null || options.KeyId is not null, $"{Section}:KeyId must be set when {KeyKey} is set.");
        services.AddSingleton<RedactionPolicy>();
        services.TryAddSingleton<IRedactingFormatter, RedactingFormatter>();

        // The only provider YAF.Application registers is its erasing fallback.
        var provider = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(IRedactorProvider) && !descriptor.IsKeyedService);
        if (provider is null || provider.ImplementationType?.Assembly == typeof(YafActivity).Assembly)
        {
            services.Replace(ServiceDescriptor.Singleton<IRedactorProvider>(serviceProvider => serviceProvider.GetRequiredService<RedactionPolicy>()));
            services.AddSingleton<IStartupCheck>(serviceProvider => serviceProvider.GetRequiredService<RedactionPolicy>());
        }

        return services;
    }

    // The policy, and its startup check: whether a key is required is known only to a host with an environment.
    private sealed partial class RedactionPolicy : IRedactorProvider, IStartupCheck
    {
        private static readonly DataClassificationSet s_public = new(YafTaxonomy.Public);
        private static readonly DataClassificationSet s_internal = new(YafTaxonomy.Internal);
        private static readonly DataClassificationSet s_personal = new(YafTaxonomy.Personal);
        private static readonly DataClassificationSet s_secret = new(YafTaxonomy.Secret);

        private readonly IOptions<RedactionOptions> _options;
        private readonly IServiceProvider _services;
        private readonly IHostEnvironment? _environment;
        private readonly Lazy<Redactor> _personal;

        public RedactionPolicy(IOptions<RedactionOptions> options, IServiceProvider services)
        {
            _options = options;
            _services = services;
            _environment = services.GetService<IHostEnvironment>();
            _personal = new Lazy<Redactor>(CreatePersonal);
        }

        public string Name => "redaction-key";

        public Redactor GetRedactor(DataClassificationSet classifications)
        {
            ArgumentNullException.ThrowIfNull(classifications);
            if (s_public.Equals(classifications) || s_internal.Equals(classifications))
            {
                return NullRedactor.Instance;
            }

            if (s_secret.Equals(classifications))
            {
                return MaskingRedactor.Instance;
            }

            // SensitivePersonal, an unknown or foreign classification and any combination are erased.
            return s_personal.Equals(classifications) ? _personal.Value : ErasingRedactor.Instance;
        }

        public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
        {
            RedactionOptions options;
            try
            {
                options = _options.Value;
            }
            catch (Exception exception) when (exception is OptionsValidationException or InvalidOperationException)
            {
                // The validation of the section reports it.
                return ValueTask.FromResult(StartupCheckResult.Ok());
            }

            if (options.Key is not null || _environment is null)
            {
                return ValueTask.FromResult(StartupCheckResult.Ok());
            }

            if (!_environment.IsDevelopment())
            {
                return ValueTask.FromResult(StartupCheckResult.Failed(
                    $"{KeyKey} is required outside Development: set it to the HMAC key of the redaction key ring (base64, at least 44 characters).",
                    KeyKey));
            }

            _ = _personal.Value;
            // The logger factory is resolved here: with redaction enabled it depends on this provider.
            var loggerFactory = _services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
            Log.KeyGenerated(loggerFactory.CreateLogger("YAF.Infrastructure.Redaction"), KeyKey);
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        private Redactor CreatePersonal()
        {
            var options = _options.Value;
            var key = options.Key ?? (_environment?.IsDevelopment() == true ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) : null);
            return key is null
                ? ErasingRedactor.Instance
                : new HmacRedactor(Options.Create(new HmacRedactorOptions { KeyId = options.KeyId ?? 0, Key = key }));
        }

        private static partial class Log
        {
            [LoggerMessage(EventId = TelemetryCatalog.RedactionKeyGenerated, EventName = nameof(TelemetryCatalog.RedactionKeyGenerated),
                Level = LogLevel.Warning,
                Message = "{ConfigurationKey} is not set: a redaction key was generated for this process, so personal data is hashed with a key no other process shares")]
            public static partial void KeyGenerated(ILogger logger, string configurationKey);
        }
    }
}
