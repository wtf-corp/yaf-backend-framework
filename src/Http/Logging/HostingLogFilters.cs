using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YAF.Http.Logging;

// Keeps out the ASP.NET Core records that hold a request's path or query (12 §2 rule 3; #1068): hosting's "Request starting", "Request
// finished" and "Request reached the end of the middleware pipeline" (Information), and the routing matcher's records of each candidate
// (Debug) (ASP.NET Core 11.0.0). A rule for each category is set for every provider that a rule names, after the app's own rules, so that a
// rule of the app for the provider or for the category does not let them back in. Its level is the higher of YAF's and of the app's rule
// that LoggerRuleSelector would choose for the provider and the category without it, and it keeps that rule's filter, so that what the app
// turned off, by a wildcard or a filter function too, stays off (#1077). Hosting's warnings and critical errors stay.
// YAF's rule for a category C is written "C*C" (#1125 item 1): the selector keeps the longest matching rule and lets the text before the
// '*' and the text after it overlap, so an app rule such as "C*s" is longer than C and would win. No rule that matches C is longer than
// "C*C", and an equal one loses because YAF's comes last. Neither category has a proper prefix that is also a suffix, so "C*C" matches
// only C and categories at least twice as long that start and end with C.
// The selector matches a provider's rules under its full type name and under its alias (#1125 item 2), so for each registered provider the
// app's rule is chosen with both names and YAF's rule is added under the full name. A name in the rules that belongs to no registered
// provider gets a rule of its own, as does the rule without a provider. A provider added through ILoggerFactory.AddProvider is not
// registered and is seen only by the names in the rules: a rule under its alias and one under its full name are each read alone.
internal sealed class HostingLogFilters(IEnumerable<ILoggerProvider> providers) : IPostConfigureOptions<LoggerFilterOptions>
{
    private static readonly (string Category, LogLevel Level)[] s_rules =
    [
        ("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning),
        ("Microsoft.AspNetCore.Routing.Matching.DfaMatcher", LogLevel.Information),
    ];

    public void PostConfigure(string? name, LoggerFilterOptions options)
    {
        var appRules = options.Rules.ToList();
        var registered = providers
            .Select(static provider => provider.GetType())
            .Distinct()
            .Select(static type => (Name: type.FullName, Alias: Alias(type)))
            .ToList();
        var unregistered = appRules
            .Select(static rule => rule.ProviderName)
            .Append(null)
            .Distinct()
            .Where(ruleName => ruleName is null || !registered.Exists(provider => provider.Name == ruleName || provider.Alias == ruleName))
            .Select(static ruleName => (Name: ruleName, Alias: (string?)null));
        foreach (var (providerName, alias) in registered.Concat(unregistered))
        {
            foreach (var (category, level) in s_rules)
            {
                var chosen = Select(appRules, providerName, alias, category);
                var appLevel = chosen is null ? options.MinLevel : chosen.LogLevel ?? LogLevel.Trace;
                options.Rules.Add(
                    new LoggerFilterRule(providerName, $"{category}*{category}", appLevel > level ? appLevel : level, chosen?.Filter));
            }
        }
    }

    // The alias as ProviderAliasUtilities (Microsoft.Extensions.Logging 11.0.0) reads it: the first constructor argument of the first
    // attribute on the type whose type is named Microsoft.Extensions.Logging.ProviderAliasAttribute; an empty one counts as none.
    private static string? Alias(Type type)
    {
        var attribute = CustomAttributeData.GetCustomAttributes(type).FirstOrDefault(static data =>
            data.AttributeType.FullName == "Microsoft.Extensions.Logging.ProviderAliasAttribute" && data.ConstructorArguments.Count > 0);
        var alias = attribute?.ConstructorArguments[0].Value?.ToString();
        return string.IsNullOrEmpty(alias) ? null : alias;
    }

    // The rule LoggerRuleSelector (Microsoft.Extensions.Logging 11.0.0) chooses for a provider named by its full name or its alias and a
    // category: a rule of the provider before one without a provider, then the longest matching category, then the last; a category may
    // hold one '*', the text before it a prefix and the text after it a suffix of the category, both ignoring case.
    private static LoggerFilterRule? Select(List<LoggerFilterRule> rules, string? name, string? alias, string category)
    {
        LoggerFilterRule? current = null;
        foreach (var rule in rules)
        {
            if ((rule.ProviderName is not null && rule.ProviderName != name && rule.ProviderName != alias)
                || !Matches(rule.CategoryName, category))
            {
                continue;
            }

            if (current?.ProviderName is not null && rule.ProviderName is null)
            {
                continue;
            }

            if (current?.ProviderName is null && rule.ProviderName is not null)
            {
                current = rule;
                continue;
            }

            if (current?.CategoryName is not null && (rule.CategoryName is null || current.CategoryName.Length > rule.CategoryName.Length))
            {
                continue;
            }

            current = rule;
        }

        return current;
    }

    private static bool Matches(string? pattern, string category)
    {
        if (pattern is null)
        {
            return true;
        }

        var wildcard = pattern.IndexOf('*', StringComparison.Ordinal);
        var prefix = wildcard < 0 ? pattern : pattern[..wildcard];
        var suffix = wildcard < 0 ? string.Empty : pattern[(wildcard + 1)..];
        return category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && category.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }
}
