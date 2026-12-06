using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YAF.Http.Logging;

// Keeps out the ASP.NET Core records that hold a request's path or query (12 §2 rule 3; #1068): hosting's "Request starting", "Request
// finished" and "Request reached the end of the middleware pipeline" (Information), and the routing matcher's records of each candidate
// (Debug) (ASP.NET Core 11.0.0). A rule for each category is set for every provider that a rule names, after the app's own rules, so that a
// rule of the app for the provider or for the category does not let them back in. Its level is the higher of YAF's and of every rule of
// the app that applies to the category, so that what the app turned off stays off. Hosting's warnings and critical errors stay.
internal sealed class HostingLogFilters : IPostConfigureOptions<LoggerFilterOptions>
{
    private static readonly (string Category, LogLevel Level)[] s_rules =
    [
        ("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning),
        ("Microsoft.AspNetCore.Routing.Matching.DfaMatcher", LogLevel.Information),
    ];

    public void PostConfigure(string? name, LoggerFilterOptions options)
    {
        var providers = options.Rules.Select(static rule => rule.ProviderName).Append(null).Distinct().ToList();
        foreach (var provider in providers)
        {
            foreach (var (category, level) in s_rules)
            {
                var highest = options.Rules
                    .Where(rule => (rule.ProviderName is null || rule.ProviderName == provider) && rule.LogLevel is not null
                        && (rule.CategoryName is null || (!rule.CategoryName.Contains('*', StringComparison.Ordinal)
                            && category.StartsWith(rule.CategoryName, StringComparison.OrdinalIgnoreCase))))
                    .Select(static rule => rule.LogLevel!.Value)
                    .Append(options.MinLevel)
                    .Append(level)
                    .Max();
                options.Rules.Add(new LoggerFilterRule(provider, category, highest, filter: null));
            }
        }
    }
}
