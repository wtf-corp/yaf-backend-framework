using global::Aspire.Hosting;
using global::Aspire.Hosting.ApplicationModel;

namespace YAF.Aspire.Hosting;

/// <summary>Adds the RabbitMQ broker that YAF's RabbitMQ transport (<c>YAF.Messaging.RabbitMq</c>) connects to, in an app's AppHost.</summary>
public static class YafRabbitMqBuilderExtensions
{
    // The broker version YAF's suites run on (ADR-0019 decision 8), so that an Aspire upgrade does not change it silently.
    private const string ImageTag = "4.4";

    /// <summary>
    /// Adds a RabbitMQ server resource with Aspire's <c>AddRabbitMQ</c>, its image tag fixed at the broker version YAF is tested
    /// against (<c>4.4</c>).
    /// </summary>
    /// <remarks>
    /// A project that references the resource with <c>WithReference</c> receives its URI as the connection string
    /// <c>ConnectionStrings:&lt;name&gt;</c>. Name it <c>rabbit</c>, the default of <c>Messaging:RabbitMq:ConnectionName</c>, or set that key
    /// to the name chosen. The user name and password are Aspire's generated parameters.
    /// </remarks>
    /// <param name="builder">The AppHost's application builder.</param>
    /// <param name="name">The resource name, which is also the name of the connection string it injects.</param>
    /// <returns>The builder of the RabbitMQ server resource, for further configuration such as <c>WithDataVolume</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <example>
    /// <code>
    /// var rabbit = builder.AddYafRabbitMq("rabbit");
    /// builder.AddProject&lt;Projects.Catalog_Api&gt;("catalog-api")
    ///     .WithReference(rabbit)
    ///     .WithEnvironment("Messaging__Transport", "RabbitMq");
    /// </code>
    /// </example>
    public static IResourceBuilder<RabbitMQServerResource> AddYafRabbitMq(this IDistributedApplicationBuilder builder, string name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return builder.AddRabbitMQ(name).WithImageTag(ImageTag);
    }
}
