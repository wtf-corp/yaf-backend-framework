namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Takes an aggregate's data class, or a child's, out of the audit trail (<c>05</c> §7): its changes write no row to <c>yaf_audit</c>.
/// Aggregate data classes and their children are audited by default in a context that implements <see cref="IAuditDbContext"/>.
/// </summary>
/// <remarks>The reason is kept for review: a change that is not audited leaves no evidence.</remarks>
/// <example>
/// <code language="csharp">
/// [MementoData]
/// [NotAudited("A cache of the speakers' public profiles, rebuilt from audited rows.")]
/// internal sealed partial class SpeakerProfileData : SpeakerProfile.IMemento;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class NotAuditedAttribute : Attribute
{
    /// <summary>Initializes a new instance with the reason the class is not audited.</summary>
    /// <param name="reason">Why the class's changes need no audit row.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or white space.</exception>
    public NotAuditedAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>Gets why the class is not audited.</summary>
    public string Reason { get; }
}
