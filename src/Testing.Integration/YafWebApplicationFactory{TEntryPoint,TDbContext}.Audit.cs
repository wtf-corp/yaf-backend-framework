namespace YAF.Testing.Integration;

// factory.Audit (plan 0023, T60): the app's audit sealer and verifier, run once from a test.
public partial class YafWebApplicationFactory<TEntryPoint, TDbContext>
{
    private AuditOperations? _audit;

    /// <summary>Gets the operations that seal and verify the app's audit trail once, from a test (15 §3.2).</summary>
    /// <remarks>Reading it does not start the app; calling one of its operations does.</remarks>
    public AuditOperations Audit => _audit ??= new AuditOperations(() => Services);
}
