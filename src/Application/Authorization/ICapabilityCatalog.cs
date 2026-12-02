namespace YAF.Application.Authorization;

/// <summary>
/// Marks a class whose public static <see cref="Feature"/> fields declare a service's features and their permissions. A service
/// registers it with <see cref="YafApplicationBuilder.AddCapabilities{TCatalog}"/>; the pairs a <see cref="RequiresPermissionAttribute"/>
/// names must be declared in a catalogue of the same service.
/// </summary>
/// <example>
/// <code language="csharp">
/// public sealed class Capabilities : ICapabilityCatalog
/// {
///     public static readonly Feature Sessions = Feature.Define("sessions",
///         Permission.Define("view"), Permission.Define("manage"), Permission.Define("publish", privileged: true));
/// }
/// </code>
/// </example>
public interface ICapabilityCatalog;
