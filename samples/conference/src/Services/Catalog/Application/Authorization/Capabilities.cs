using YAF.Application.Authorization;

namespace YAF.Samples.Conference.Catalog.Application.Authorization;

/// <summary>The features of the Catalog service and their permissions, which its requests name in their markers.</summary>
#region capabilities
public sealed class Capabilities : ICapabilityCatalog
{
    /// <summary>
    /// The conference's sessions: <c>view</c> reads them, <c>manage</c> creates and changes them, <c>publish</c>, which is privileged,
    /// makes one visible to everyone, and <c>cancel</c> cancels a published one.
    /// </summary>
    public static readonly Feature Sessions = Feature.Define("sessions",
        Permission.Define("view"), Permission.Define("manage"), Permission.Define("publish", privileged: true), Permission.Define("cancel"));
}
#endregion
