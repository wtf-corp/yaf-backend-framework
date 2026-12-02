namespace YAF.Application.Authorization;

/// <summary>
/// Declares that a request may be sent by any authenticated user and needs no tenant: it acts on the caller's own data. It is one of the
/// four authorization markers, and a request type carries exactly one of them.
/// </summary>
/// <remarks>
/// A user-scoped request cannot require a tenant permission. The marker is not inherited: a derived request declares its own.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class UserScopedAttribute : Attribute;
