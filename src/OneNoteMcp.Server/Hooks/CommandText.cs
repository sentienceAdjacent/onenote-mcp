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
    // Stands for a space inside a name, so that a space between two arguments still separates them.
    private const char NameSpace = '\x01';

    /// <summary>The plain text before and after <c>..</c> is resolved: after, a name that a later argument's <c>..</c> follows may be gone.</summary>
    internal static string[] Plain(string command, GuardFolders folders)
    {
        var text = SubexpressionVariable().Replace(command, "$1");
        text = Repeat(text, 5, t => JoinCall().Replace(t, m => Joined(m.Groups["args"].Value)));
        text = Quoted().Replace(text, m => m.Value.Replace(' ', NameSpace));
        text = text.Replace("\\ ", NameSpace.ToString(), StringComparison.Ordinal)
            .Replace("` ", NameSpace.ToString(), StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace("\"", string.Empty, StringComparison.Ordinal)
            .Replace("'", string.Empty, StringComparison.Ordinal);
        text = Variable().Replace(text, m => Value(m, folders));
        text = Slashes().Replace(text, "/");
        text = DotSegment().Replace(text, string.Empty);
        var resolved = PathRun().Replace(text, m => WithoutParents(m.Value));
        return [text.Replace(NameSpace, ' '), resolved.Replace(NameSpace, ' ')];
    }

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
    private static string WithoutParents(string path)
    {
        if (!path.Contains("/..", StringComparison.Ordinal))
        {
            return path;
        }

        var names = new List<string>();
        foreach (var part in path.Split('/'))
        {
            var isParent = part.StartsWith("..", StringComparison.Ordinal) && (part.Length == 2 || part[2] is NameSpace or '(' or ')' or ',');
            if (isParent && names.Count > 1 && names[^1] is not ".." && !names[^1].EndsWith(NameSpace + "..", StringComparison.Ordinal))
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
        return string.IsNullOrEmpty(value) ? match.Value : value.Replace(' ', NameSpace);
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

    [GeneratedRegex(@"\$\{?(?:env:)?(?<name>LOCALAPPDATA|APPDATA|USERPROFILE|HOME)\b\}?|%(?<name>LOCALAPPDATA|APPDATA|USERPROFILE)%|%HOMEDRIVE%%HOMEPATH%|(?<![^\s\x01=:;|&(>])~(?=[\\/])", Options, 1000)]
    private static partial Regex Variable();

    [GeneratedRegex(@"[\\/]+", Options)]
    private static partial Regex Slashes();

    [GeneratedRegex(@"(?:/\.)+(?=[/\s\x01;|&()<>,]|\z)", Options, 1000)]
    private static partial Regex DotSegment();

    [GeneratedRegex(@"[^\s;|&<>]+", Options)]
    private static partial Regex PathRun();
}
