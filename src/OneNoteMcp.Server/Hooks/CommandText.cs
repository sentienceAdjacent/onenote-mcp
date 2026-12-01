using System.Text.RegularExpressions;

namespace OneNoteMcp.Server.Hooks;

/// <summary>
/// Rewrites a shell command's text so that the plain ways to write one path read alike, for <see cref="JournalGuard"/> to
/// match beside the text as it is: path-joining calls joined, quotes and escapes of spaces removed, the profile and
/// application-data variables and <c>~</c> replaced, one kind of slash, and <c>.</c> and <c>..</c> resolved. For matching
/// only: the result isn't a command.
/// </summary>
internal static partial class CommandText
{
    // What ends one path in a command. Inside quotes, or escaped, each is part of a name, and a private character stands
    // for it until the parents are resolved, so it doesn't end the path there.
    private const string Separators = " ;&|<>,\t\r\n";
    private const char FirstHidden = '\xE000';
    private const string Hidden = "\xE000-\xE009";

    /// <summary>The plain text before and after <c>..</c> is resolved: after, a name that a later argument's <c>..</c> follows may be gone.</summary>
    internal static string[] Plain(string command, GuardFolders folders)
    {
        var text = SubexpressionVariable().Replace(command, "$1");
        text = Repeat(text, 5, t => JoinCall().Replace(t, m => Joined(m.Groups["args"].Value)));
        text = Quoted().Replace(text, m => Hide(m.Value));
        text = text.Replace("\\ ", Hide(" "), StringComparison.Ordinal)
            .Replace("` ", Hide(" "), StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace("\"", string.Empty, StringComparison.Ordinal)
            .Replace("'", string.Empty, StringComparison.Ordinal);
        text = Variable().Replace(text, m => Value(m, folders));
        text = Slashes().Replace(text, "/");
        text = DotSegment().Replace(text, string.Empty);

        // A quoted "x .." may be one name, or the end of one argument and the start of the next: both readings are matched.
        string[] readings =
        [
            text,
            PathRun().Replace(text, m => WithoutParents(m.Value, oneName: true)),
            PathRun().Replace(text, m => WithoutParents(m.Value, oneName: false)),
        ];
        return [.. readings.Distinct(StringComparer.Ordinal).Select(Show)];
    }

    private static string Hide(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            var index = Separators.IndexOf(source[i], StringComparison.Ordinal);
            span[i] = index >= 0 ? (char)(FirstHidden + index)
                : char.IsWhiteSpace(source[i]) ? FirstHidden
                : source[i];
        }
    });

    private static string Show(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            span[i] = IsHidden(source[i]) ? Separators[source[i] - FirstHidden] : source[i];
        }
    });

    private static bool IsHidden(char c) => c >= FirstHidden && c < FirstHidden + Separators.Length;

    private static string Repeat(string text, int passes, Func<string, string> step)
    {
        for (var i = 0; i < passes; i++)
        {
            var next = step(text);
            if (next == text)
            {
                break;
            }

            text = next;
        }

        return text;
    }

    /// <summary>Drops each name in one path that a <c>..</c> follows, in one pass; never what stands before the first slash.</summary>
    private static string WithoutParents(string path, bool oneName)
    {
        if (!path.Contains("/..", StringComparison.Ordinal))
        {
            return path;
        }

        var names = new List<string>();
        foreach (var part in path.Split('/'))
        {
            var isParent = part.StartsWith("..", StringComparison.Ordinal) && (part.Length == 2 || IsHidden(part[2]) || part[2] is '(' or ')');
            if (isParent && names.Count > 1 && names[^1] is not ".." && (oneName || !EndsWithHiddenParent(names[^1])))
            {
                names.RemoveAt(names.Count - 1);
                names[^1] += part[2..];
            }
            else
            {
                names.Add(part);
            }
        }

        return string.Join('/', names);
    }

    private static bool EndsWithHiddenParent(string name) => name is [.., var before, '.', '.'] && IsHidden(before);

    private static string Joined(string arguments)
    {
        var parts = JoinArgument().Matches(arguments).Select(m => m.Value.Trim('"', '\'')).Where(p => !OptionName().IsMatch(p) && p.Length > 0);
        return " \"" + string.Join('/', parts) + "\"";
    }

    private static string Value(Match match, GuardFolders folders)
    {
        var name = match.Groups["name"].Value.ToUpperInvariant();
        var value = name switch
        {
            "LOCALAPPDATA" => folders.LocalAppData,
            "APPDATA" => folders.AppData,
            _ => folders.UserProfile,
        };
        return string.IsNullOrEmpty(value) ? match.Value : Hide(value);
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // "$($env:X)" in PowerShell.
    [GeneratedRegex(@"\$\(\s*(\$[\w:{}]+)\s*\)", Options, 1000)]
    private static partial Regex SubexpressionVariable();

    // Join-Path a b …, in parentheses or not; [IO.Path]::Combine(a, b, …) and os.path.join(a, b, …).
    [GeneratedRegex(@"(?:(?<open>\(\s*)?\bJoin-Path(?<args>(?>\s+(?:""[^""]*""|'[^']*'|[^\s();|&""'])+)+)(?(open)\s*\)?)|(?:\bCombine|\bpath\.join)\((?<args>(?>(?:[^()]|\([^()]*\))*))\))", Options, 1000)]
    private static partial Regex JoinCall();

    [GeneratedRegex(@"""[^""]*""|'[^']*'|[^\s,""']+", Options, 1000)]
    private static partial Regex JoinArgument();

    [GeneratedRegex(@"""[^""]*""|'[^']*'", Options, 1000)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\A-[a-z]+\z", Options)]
    private static partial Regex OptionName();

    [GeneratedRegex(@"\$\{?(?:env:)?(?<name>LOCALAPPDATA|APPDATA|USERPROFILE|HOME)\b\}?|%(?<name>LOCALAPPDATA|APPDATA|USERPROFILE)%|%HOMEDRIVE%%HOMEPATH%|(?<![^\s" + Hidden + @"=:;|&(>])~(?=[\\/])", Options, 1000)]
    private static partial Regex Variable();

    [GeneratedRegex(@"[\\/]+", Options)]
    private static partial Regex Slashes();

    [GeneratedRegex(@"(?:/\.)+(?=[/\s" + Hidden + @";|&()<>,]|\z)", Options, 1000)]
    private static partial Regex DotSegment();

    [GeneratedRegex(@"[^\s;|&<>,]+", Options)]
    private static partial Regex PathRun();
}
