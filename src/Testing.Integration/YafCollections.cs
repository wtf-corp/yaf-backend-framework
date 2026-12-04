namespace YAF.Testing.Integration;

/// <summary>Names of the xUnit collections that YAF's test support defines the use of (15 §3.2).</summary>
public static class YafCollections
{
    /// <summary>
    /// The collection for tests of behaviour that is not tenant-scoped: cross-tenant elevation, cron fan-out, the relay and runners, the
    /// sealer, retention and partition drops. Its tests share a host and a database of their own, so they neither disturb nor are disturbed
    /// by tests that isolate by tenant.
    /// </summary>
    /// <example>
    /// <code>
    /// [CollectionDefinition(YafCollections.Global)]
    /// public sealed class GlobalCatalogApp() : YafWebApplicationFactory&lt;Program, CatalogDbContext&gt;("catalog"), ICollectionFixture&lt;GlobalCatalogApp&gt;;
    ///
    /// [Collection(YafCollections.Global)]
    /// public sealed class SessionCountTests(GlobalCatalogApp app)
    /// {
    ///     // …
    /// }
    /// </code>
    /// </example>
    public const string Global = "YAF.Global";
}
