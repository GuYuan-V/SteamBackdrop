using System.Text.RegularExpressions;

namespace SteamMhConfigTool;

internal static class SteamNavigationStyles
{
    private const string Class = @"\.[A-Za-z_-][A-Za-z0-9_-]*";
    private static readonly Regex Underline = new(
        $@"^(?<item>{Class})(?<active>{Class}):not\((?<disabled>{Class})\)\s+(?<text>{Class})(?<after>::?after)$",
        RegexOptions.CultureInvariant);

    // Find a unique navigation family by its underline, typography and matching text states.
    // Ignore unrelated buttons, selector lists and nested selectors instead of widening the scope.
    internal static List<SteamStyleRule> ForTab(IReadOnlyList<SteamStyleRule> rules, int tab, string label)
    {
        if (tab is < 1 or > 4) return [];
        List<SteamStyleRule> result = [];
        var seen = new HashSet<(string File, string Selector)>();
        foreach (var marker in rules)
        {
            if (!marker.Selector.EndsWith(":after", StringComparison.Ordinal) ||
                !Has(marker, "content") || !Has(marker, "height") || !Has(marker, "background")) continue;
            var match = Underline.Match(marker.Selector);
            if (!match.Success || !seen.Add((marker.FileName, marker.Selector))) continue;
            string item = match.Groups["item"].Value;
            string text = match.Groups["text"].Value;
            string disabled = match.Groups["disabled"].Value;
            string selected = $"{item}{match.Groups["active"].Value}:not({disabled}) {text}";
            string hovered = $"{item}:hover:not({disabled}) {text}";
            var family = rules.Where(r => r.FileName == marker.FileName &&
                r.Selector.StartsWith(item, StringComparison.Ordinal) && r.Scopes[^1] == r.Selector)
                .ToLookup(r => r.Selector, StringComparer.Ordinal);
            if (!family[item].Any(r => Has(r, "cursor", "pointer") && Has(r, "text-transform", "uppercase") &&
                    Has(r, "font-size") && Has(r, "padding")) ||
                !family[$"{item} {text}"].Any(r => Has(r, "color")) ||
                !family[hovered].Any(r => Has(r, "color")) ||
                !family[selected].Any(r => Has(r, "color") && Has(r, "font-weight"))) continue;
            if (result.Count != 0) return []; // Ambiguous family after a client update.

            // Count only navigation items, excluding the two arrow SVGs. A profile label
            // wraps its name in a span. It moves to slot 3 if Community is absent and
            // is not necessarily the last item when the Console tab is present.
            string position = tab switch
            {
                3 => $":nth-child(3 of {item}):not(:has(> div > span)):has(+ {item} > div > span)",
                4 => $":is(:nth-child(3 of {item}),:nth-child(4 of {item})):has(> div > span)",
                _ => $":nth-child({tab} of {item})"
            };
            string target = $"html.smh-main {item}{position}";
            void Add(string selector, string title)
            {
                foreach (var original in family[selector])
                    result.Add(new SteamStyleRule(original.FileName, original.Scopes, original.Declarations,
                        $"{label} · {title}", target + original.Selector[item.Length..]));
            }

            Add($"{item} {text}", "普通文字");
            Add(hovered, "悬停文字");
            Add(selected, "选中文字");
            Add(marker.Selector, "选中下划线");
            Add($"{item} {text}:active", "按下文字");
            Add($"{item}{disabled} {text}", "不可用文字");
            Add(item, "导航项");
        }
        return result;
    }

    private static bool Has(SteamStyleRule rule, string property, string? value = null) =>
        rule.Declarations.Any(d => d.Name == property && (value == null || d.Value == value));

    // Use just the validated class names in the offline example. No Steam HTML,
    // remote content or personal details are loaded into WebView2.
    internal static string PreviewTabs(IEnumerable<SteamStyleRule>? rules, int selected)
    {
        var family = rules?.Select(r => Underline.Match(r.Selector)).FirstOrDefault(m => m.Success);
        string Name(string group) => family == null ? "sample-" + group : family.Groups[group].Value[1..];
        string[] titles = ["商店", "库", "社区", "<span>个人资料</span>"];
        return string.Concat(titles.Select((title, index) =>
        {
            bool active = index + 1 == selected;
            string state = active ? " " + Name("active") : "";
            string current = active ? " data-smh-accent-text=\"1\"" : "";
            return $"<div class=\"{Name("item")}{state}\"><div class=\"{Name("text")}\"{current}>{title}</div></div>";
        }));
    }
}
