using YAF.Core.Results;
using YAF.Domain.Rules;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions.Rules;

/// <summary>A session has a title that is not blank.</summary>
/// <param name="title">The title to check.</param>
public sealed class TitleRequired(string? title) : IBusinessRule
{
    /// <inheritdoc />
    public ErrorDescriptor Error => Session.Errors.TitleRequired;

    /// <inheritdoc />
    public bool IsSatisfied() => !string.IsNullOrWhiteSpace(title);
}
