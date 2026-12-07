namespace YAF.Domain.Mementos;

/// <summary>
/// Marks a memento interface whose personal data belongs to no single data subject, so it does not implement
/// <see cref="IDataSubjectOwnedMemento"/>. Its protected members are encrypted with the key ring, not with a subject's key.
/// </summary>
/// <remarks>The reason is kept for review and appears in the data inventory.</remarks>
/// <example>
/// <code language="csharp">
/// [NoDataSubject("the contact belongs to a company, not to one person")]
/// public interface ISupplierMemento : IAggregateMemento
/// {
///     [PersonalData(PersonalDataCategory.Contact)]
///     string ContactEmail { get; set; }
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Interface, AllowMultiple = false, Inherited = false)]
public sealed class NoDataSubjectAttribute : Attribute
{
    /// <summary>Initializes a new instance with the reason the memento names no data subject.</summary>
    /// <param name="reason">Why the personal data belongs to no single data subject.</param>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or white space.</exception>
    public NoDataSubjectAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>Gets why the personal data belongs to no single data subject.</summary>
    public string Reason { get; }
}
