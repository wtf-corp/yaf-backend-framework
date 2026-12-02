namespace YAF.Application.Authorization;

/// <summary>
/// Declares that a request may be sent by anyone, also by a caller who is not authenticated. It is one of the four authorization
/// markers, and a request type carries exactly one of them.
/// </summary>
/// <remarks>
/// Use it only for data that is public by design. The marker is not inherited: a derived request declares its own.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AllowAnonymousRequestAttribute : Attribute;
