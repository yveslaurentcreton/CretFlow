using System.Reflection;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using OpenTelemetry.Logs;

namespace CretFlow.Api;

// The host's request lines quote the query string, which on the OAuth redirect holds the code and the state
// (REQ-054); they are kept at Warning for every logging provider, whatever the configuration says. A rule for one
// provider beats a rule for all, a longer category beats a shorter one (a wildcard counts its length), and among equal
// rules the last wins. So this runs after every other configuration of the rules, also after a reload of the
// configuration, and:
// - raises every rule that matches the category and is at least as long as it (a wildcard such as "...Diagnostics*")
//   to at least Warning;
// - adds a rule at Warning for the category itself, for all providers, for the console and OpenTelemetry providers by
//   type name and alias, and for every other provider that a rule names.
// A provider that no rule names gets the rule for all providers.
internal sealed class RequestLineLogRules : IPostConfigureOptions<LoggerFilterOptions>
{
    private const LogLevel Level = LogLevel.Warning;

    private static readonly Type[] KnownProviders = [typeof(ConsoleLoggerProvider), typeof(OpenTelemetryLoggerProvider)];

    public void PostConfigure(string? name, LoggerFilterOptions options)
    {
        var category = HostSetup.RequestLineLogCategory;
        for (var i = 0; i < options.Rules.Count; i++)
        {
            var rule = options.Rules[i];
            if (rule.CategoryName is { } ruleCategory && ruleCategory.Length >= category.Length && Matches(ruleCategory, category) && !(rule.LogLevel >= Level))
            {
                options.Rules[i] = new LoggerFilterRule(rule.ProviderName, rule.CategoryName, Level, rule.Filter);
            }
        }

        var providers = options.Rules.Select(rule => rule.ProviderName)
            .Concat(KnownProviders.Select(provider => provider.FullName))
            .Concat(KnownProviders.Select(provider => provider.GetCustomAttribute<ProviderAliasAttribute>()?.Alias))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        options.Rules.Add(new LoggerFilterRule(providerName: null, category, Level, filter: null));
        foreach (var provider in providers)
        {
            options.Rules.Add(new LoggerFilterRule(provider, category, Level, filter: null));
        }
    }

    // As the logging rules match: one wildcard at most, ignoring case.
    private static bool Matches(string ruleCategory, string category)
    {
        var wildcard = ruleCategory.IndexOf('*', StringComparison.Ordinal);
        return wildcard < 0
            ? category.StartsWith(ruleCategory, StringComparison.OrdinalIgnoreCase)
            : category.StartsWith(ruleCategory[..wildcard], StringComparison.OrdinalIgnoreCase)
                && category.EndsWith(ruleCategory[(wildcard + 1)..], StringComparison.OrdinalIgnoreCase);
    }
}
