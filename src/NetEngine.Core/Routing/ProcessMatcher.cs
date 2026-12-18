using NetEngine.Core.Models;

namespace NetEngine.Core.Routing;

/// <summary>Matches processes against rules and detects overlapping rules.</summary>
public static class ProcessMatcher
{
    public static bool Matches(AppRule rule, ProcessInfo process)
    {
        if (!rule.Enabled || string.IsNullOrEmpty(process.Name))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.ExecutablePath) &&
            process.PathAccessible &&
            !string.IsNullOrWhiteSpace(process.Path) &&
            string.Equals(process.Path, rule.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var pattern in rule.ProcessNames)
        {
            if (WildcardMatch(pattern, process.Name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>First enabled rule in list order wins. Users control priority by reordering rules.</summary>
    public static AppRule? FindRule(IReadOnlyList<AppRule> rules, ProcessInfo process)
    {
        foreach (var rule in rules)
        {
            if (Matches(rule, process))
            {
                return rule;
            }
        }

        return null;
    }

    /// <summary>Case-insensitive wildcard match supporting * (any sequence) and ? (single character).</summary>
    public static bool WildcardMatch(string pattern, string text)
    {
        if (pattern.Length == 0)
        {
            return text.Length == 0;
        }

        var p = 0;
        var t = 0;
        var star = -1;
        var mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(text[t])))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star != -1)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    public readonly record struct RuleConflict(AppRule First, AppRule Second, string Pattern);

    public static IReadOnlyList<RuleConflict> FindConflicts(IReadOnlyList<AppRule> rules)
    {
        var conflicts = new List<RuleConflict>();
        var enabled = rules.Where(r => r.Enabled).ToList();
        for (var i = 0; i < enabled.Count; i++)
        {
            for (var j = i + 1; j < enabled.Count; j++)
            {
                var a = enabled[i];
                var b = enabled[j];
                string? shared = null;

                foreach (var pa in a.ProcessNames)
                {
                    foreach (var pb in b.ProcessNames)
                    {
                        if (PatternsOverlap(pa, pb))
                        {
                            shared = pa;
                            break;
                        }
                    }

                    if (shared is not null)
                    {
                        break;
                    }
                }

                if (shared is null &&
                    !string.IsNullOrWhiteSpace(a.ExecutablePath) &&
                    string.Equals(a.ExecutablePath, b.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                {
                    shared = Path.GetFileName(a.ExecutablePath);
                }

                if (shared is not null)
                {
                    conflicts.Add(new RuleConflict(a, b, shared));
                }
            }
        }

        return conflicts;
    }

    public static bool PatternsOverlap(string a, string b)
    {
        a = a.Trim().ToLowerInvariant();
        b = b.Trim().ToLowerInvariant();
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        var hasWildA = a.IndexOfAny(new[] { '*', '?' }) >= 0;
        var hasWildB = b.IndexOfAny(new[] { '*', '?' }) >= 0;
        if (!hasWildA && !hasWildB)
        {
            return string.Equals(a, b, StringComparison.Ordinal);
        }

        if (!hasWildA)
        {
            return WildcardMatch(b, a);
        }

        if (!hasWildB)
        {
            return WildcardMatch(a, b);
        }

        // Both contain wildcards: compare the fixed prefixes before the first wildcard.
        var prefixA = a[..a.IndexOfAny(new[] { '*', '?' })];
        var prefixB = b[..b.IndexOfAny(new[] { '*', '?' })];
        if (prefixA.Length == 0 || prefixB.Length == 0)
        {
            return true;
        }

        return prefixA.StartsWith(prefixB, StringComparison.Ordinal) || prefixB.StartsWith(prefixA, StringComparison.Ordinal);
    }
}
