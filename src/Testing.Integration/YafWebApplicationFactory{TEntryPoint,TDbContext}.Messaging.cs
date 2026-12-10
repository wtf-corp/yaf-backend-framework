namespace YAF.Testing.Integration;

// factory.Messaging (plan 0027, T42): the app's in-memory transport, read and driven from a test.
public partial class YafWebApplicationFactory<TEntryPoint, TDbContext>
{
    private MessagingOperations? _messaging;

    /// <summary>Gets the operations over the app's integration messaging, on the in-memory transport the factory sets (15 §3.2).</summary>
    /// <remarks>Reading it starts the app.</remarks>
    /// <exception cref="InvalidOperationException">The app does not call <c>AddYafMessaging</c> with <c>UseTransportFromConfiguration</c>,
    /// or its own configuration sets another <c>Messaging:Transport</c>.</exception>
    public MessagingOperations Messaging => _messaging ??= MessagingOperations.For(Services);

    // The in-memory transport, with its topology provisioned at start (06 §6.1, §7).
    private static IEnumerable<KeyValuePair<string, string?>> MessagingConfiguration() =>
    [
        KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
        KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),
    ];
}
