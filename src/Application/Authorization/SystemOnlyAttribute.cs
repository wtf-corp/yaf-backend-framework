namespace YAF.Application.Authorization;

/// <summary>
/// Declares that a request may be sent only by the service's system actor: consumers, jobs, cron handlers and process managers. It is
/// one of the four authorization markers, and a request type carries exactly one of them.
/// </summary>
/// <remarks>
/// A request with this marker is refused for any other actor and cannot be mapped to an HTTP endpoint. The marker is not inherited: a
/// derived request declares its own.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SystemOnlyAttribute : Attribute;
