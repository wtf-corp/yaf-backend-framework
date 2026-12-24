using Microsoft.AspNetCore.Http;
using YAF.Domain;

namespace YAF.Http.Concurrency;

// 08 §3 Concurrency: the ETag of a resource is the Guid of its aggregate version in the format "N", quoted and strong.
internal static class EntityTag
{
    public static string Format(AggregateVersion version) => $"\"{version.Value:N}\"";

    // RFC 9110 §13.1.2: If-None-Match is "*" or a list of entity tags compared weakly, so W/ is ignored. A tag never holds a double quote,
    // so splitting at commas cannot make a part of another tag equal to this one.
    public static bool IfNoneMatchHolds(HttpRequest request, string tag)
    {
        foreach (var value in request.Headers.IfNoneMatch)
        {
            foreach (var candidate in (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries))
            {
                var opaque = candidate.StartsWith("W/", StringComparison.Ordinal) ? candidate[2..] : candidate;
                if (candidate == "*" || string.Equals(opaque, tag, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
