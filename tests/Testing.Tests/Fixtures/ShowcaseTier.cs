using YAF.Domain;

namespace Testing.Tests.Fixtures;

internal sealed record ShowcaseTier : Enumeration<ShowcaseTier>
{
    public static readonly ShowcaseTier Standard = new("standard", "Standard");

    public static readonly ShowcaseTier Premium = new("premium", "Premium");

    private ShowcaseTier(string code, string name)
        : base(code, name)
    {
    }
}
