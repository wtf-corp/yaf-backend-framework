using YAF.Application.Authorization;

namespace YAF.Samples.Conference.Registrations.Application.Authorization;

/// <summary>The features of the Registrations service and their permissions, which its requests name in their markers.</summary>
public sealed class Capabilities : ICapabilityCatalog
{
    /// <summary>The conference's attendees: <c>view</c> reads them, and <c>manage</c> registers them.</summary>
    public static readonly Feature Attendees = Feature.Define("attendees", Permission.Define("view"), Permission.Define("manage"));

    /// <summary>The summaries Registrations keeps of the sessions Catalog published: <c>view</c> reads them.</summary>
    public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("view"));

    /// <summary>The registrations of attendees for sessions: <c>submit</c> submits one, and <c>view</c> reads one.</summary>
    public static readonly Feature Registrations = Feature.Define("registrations", Permission.Define("submit"), Permission.Define("view"));
}
