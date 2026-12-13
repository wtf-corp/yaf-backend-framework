namespace YAF.Testing.Integration;

// factory.Messaging (plan 0027, T42): the app's in-memory transport, read and driven from a test; MessagingConfiguration (plan 0028, T7):
// the transport a derived factory runs the app on.
public partial class YafWebApplicationFactory<TEntryPoint, TDbContext>
{
    private MessagingOperations? _messaging;

    /// <summary>Gets the operations over the app's integration messaging, on the in-memory transport the factory sets (15 §3.2).</summary>
    /// <remarks>Reading it starts the app.</remarks>
    /// <exception cref="InvalidOperationException">The app does not call <c>AddYafMessaging</c> with <c>UseTransportFromConfiguration</c>,
    /// or it runs on another transport, which a derived factory's <see cref="MessagingConfiguration"/> sets; the message names that
    /// transport.</exception>
    public MessagingOperations Messaging => _messaging ??= MessagingOperations.For(Services);

    /// <summary>Returns the messaging settings the factory gives the app: by default <c>Messaging:Transport</c> <c>InMemory</c> and
    /// <c>Messaging:Topology</c> <c>Provision</c>, so that its messages stay in its process (06 §6.1, §7).</summary>
    /// <returns>The settings, as configuration keys and values. The app sees them while its <c>Program</c> runs and in its
    /// configuration.</returns>
    /// <remarks>
    /// A derived factory overrides this to run the app on another transport, such as a broker in a container (06 §8 item 6). It returns
    /// <c>Messaging:Transport</c> with the key of that transport and every setting the transport reads, such as its connection string; the
    /// app, or the derived factory in its <see cref="ConfigureWebHost"/>, registers the transport under that key, as its package's
    /// registration does. A setting the override leaves out is not given: return <c>Messaging:Topology</c> too, unless the app's own default
    /// is meant. On another transport <see cref="Messaging"/> throws <see cref="InvalidOperationException"/>, since its operations need the
    /// in-memory one; the test reads what the app did through its endpoints, its database or the broker.
    /// </remarks>
    protected virtual IEnumerable<KeyValuePair<string, string?>> MessagingConfiguration() =>
    [
        KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
        KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),
    ];
}
