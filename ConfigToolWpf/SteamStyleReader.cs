using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamMhConfigTool;

internal sealed record SteamDeclaration(string Name, string Value);

internal sealed class SteamStyleRule(string file, string[] scopes, SteamDeclaration[] declarations,
    string? displayName = null, string? overrideSelector = null)
{
    public string FileName => file;
    public string Selector { get; } = string.Join("  ", scopes.Where(s => !s.StartsWith('@')));
    public string DisplayName => displayName ?? Selector;
    public string[] Scopes => scopes;
    public SteamDeclaration[] Declarations => declarations;
    public string Summary { get; } = string.Join(" · ", declarations.Take(4).Select(d => d.Name));
    public string SearchText { get; } = file + " " + string.Join(" ", scopes) + " " +
        string.Join(";", declarations.Select(d => d.Name + ":" + d.Value)) +
        (overrideSelector == null ? "" : $" {displayName} {overrideSelector}");

    public string Format(IEnumerable<SteamDeclaration> properties, bool asOverride, bool important)
    {
        var css = new StringBuilder();
        if (asOverride)
        {
            if (displayName != null) css.AppendLine($"/* {displayName} */");
            css.AppendLine(file == SteamStyleReader.PickerSource
                ? "/* Steam 选取样式 */" : $"/* 来源 steamui/css/{file} */");
        }
        string indent = "";
        for (int i = 0; i < scopes.Length; i++)
        {
            string scope = asOverride && overrideSelector != null && i == scopes.Length - 1
                ? overrideSelector : scopes[i];
            css.Append(indent).Append(scope).AppendLine(" {");
            indent += "  ";
        }
        foreach (var prop in properties)
        {
            string value = prop.Value.Trim().TrimEnd(';').TrimEnd();
            // Avoid an unclosed block comment in a parsed value commenting out the rest of steam-overrides.css.
            int openComment = value.LastIndexOf("/*", StringComparison.Ordinal);
            if (openComment >= 0 && value.IndexOf("*/", openComment + 2, StringComparison.Ordinal) < 0)
                value = value[..openComment].TrimEnd();
            if (string.IsNullOrEmpty(value)) continue;
            css.Append(indent).Append(prop.Name).Append(": ").Append(value);
            if (important && !Regex.IsMatch(value, @"!\s*important(?:\s|/\*[\s\S]*?\*/)*$", RegexOptions.IgnoreCase))
                css.Append(" !important");
            css.AppendLine(";");
        }
        while (indent.Length > 0)
        {
            indent = indent[..^2];
            css.Append(indent).AppendLine("}");
        }
        return css.ToString();
    }
}

internal static class SteamStyleReader
{
    internal const string PickerSource = "Steam 选取样式";

    private static readonly HashSet<string> GroupRules = new(StringComparer.OrdinalIgnoreCase)
    {
        "@media", "@supports", "@container", "@layer", "@scope", "@document", "@starting-style"
    };

    public static List<SteamStyleRule> Read(string steamDir, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(steamDir)) throw new DirectoryNotFoundException("请先在主窗口选择 Steam 目录。");
        string dir = Path.Combine(steamDir, "steamui", "css");
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException($"找不到样式目录 {dir}");
        var rules = new List<SteamStyleRule>();
        foreach (string path in Directory.EnumerateFiles(dir, "*.css").Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                rules.AddRange(Parse(Path.GetFileName(path), reader.ReadToEnd(), cancellation));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn("Styles", $"Skipped unreadable CSS file={path}", ex);
            }
        }
        return rules;
    }

    // Keep the enclosing selectors and conditional at-rules so an override has the original scope.
    public static List<SteamStyleRule> Parse(string file, string css, CancellationToken cancellation = default)
    {
        var result = new List<SteamStyleRule>();
        var scopes = new List<string>();
        int pos = 0;

        void ReadBlock(bool hasSelector)
        {
            var declarations = new List<SteamDeclaration>();
            while (pos < css.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                SkipTrivia(css, ref pos);
                int start = pos;
                char delimiter = ReadToken(css, ref pos);
                string token = css[start..pos].Trim();
                if (pos < css.Length) pos++;
                if (delimiter == '{')
                {
                    bool group = token.StartsWith('@');
                    if (token.Length == 0 || scopes.Count >= 64 || (group && !GroupRules.Contains(AtRuleName(token))))
                    {
                        // @font-face, @property and animation keyframes are not style selectors.
                        int depth = 1;
                        while (depth > 0 && pos < css.Length)
                        {
                            char next = ReadToken(css, ref pos);
                            if (next == '{') depth++;
                            if (next == '}') depth--;
                            if (pos < css.Length) pos++;
                        }
                        continue;
                    }
                    scopes.Add(token);
                    ReadBlock(hasSelector || !group);
                    scopes.RemoveAt(scopes.Count - 1);
                    continue;
                }
                if (hasSelector && token.Length > 0 && !token.StartsWith('@'))
                {
                    int colon = token.IndexOf(':');
                    if (colon > 0 && colon + 1 < token.Length)
                        declarations.Add(new(token[..colon].Trim(), token[(colon + 1)..].Trim()));
                }
                if (delimiter == '}') break;
            }
            if (declarations.Count > 0) result.Add(new(file, scopes.ToArray(), declarations.ToArray()));
        }

        ReadBlock(false);
        return result;
    }

    private static string AtRuleName(string prelude)
    {
        int end = 1;
        while (end < prelude.Length && (char.IsAsciiLetter(prelude[end]) || prelude[end] == '-')) end++;
        return prelude[..end];
    }

    private static void SkipTrivia(string css, ref int pos)
    {
        while (pos < css.Length)
        {
            if (char.IsWhiteSpace(css[pos])) pos++;
            else if (css.AsSpan(pos).StartsWith("/*")) SkipComment(css, ref pos);
            else break;
        }
    }

    private static void SkipComment(string css, ref int pos)
    {
        int end = css.IndexOf("*/", pos + 2, StringComparison.Ordinal);
        pos = end < 0 ? css.Length : end + 2;
    }

    // A semicolon in a data URL or a brace inside content:"..." is part of the value.
    private static char ReadToken(string css, ref int pos)
    {
        int parens = 0, brackets = 0, braces = 0;
        bool customProperty = css.AsSpan(pos).StartsWith("--");
        char quote = '\0';
        while (pos < css.Length)
        {
            char ch = css[pos];
            if (ch == '\\') { pos = Math.Min(css.Length, pos + 2); continue; }
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                pos++;
                continue;
            }
            if (ch == '/' && css.AsSpan(pos).StartsWith("/*")) { SkipComment(css, ref pos); continue; }
            if (ch is '"' or '\'') quote = ch;
            else if (ch == '(') parens++;
            else if (ch == ')' && parens > 0) parens--;
            else if (ch == '[') brackets++;
            else if (ch == ']' && brackets > 0) brackets--;
            else if (parens == 0 && brackets == 0)
            {
                if (ch == '{' && customProperty) braces++;
                else if (ch == '}' && braces > 0) braces--;
                else if (braces == 0 && ch is '{' or '}' or ';') return ch;
            }
            pos++;
        }
        return '\0';
    }
}
