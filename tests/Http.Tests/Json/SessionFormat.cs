using YAF.Domain;

namespace Http.Tests.Json;

internal sealed record SessionFormat : Enumeration<SessionFormat>
{
    public static readonly SessionFormat Talk = new("talk", "Talk");

    public static readonly SessionFormat Workshop = new("workshop", "Workshop");

    private SessionFormat(string code, string name)
        : base(code, name)
    {
    }
}
