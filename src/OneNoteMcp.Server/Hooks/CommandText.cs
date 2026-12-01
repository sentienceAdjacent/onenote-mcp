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
    private const int MaxPasses = 50;

    internal static string Plain(string command, GuardFolders folders)
    {
        var text = SubexpressionVariable().Replace(command, "$1");
        text = Repeat(text, 5, t => JoinCall().Replace(t, m => Joined(m.Groups["args"].Value)));
        text = text.Replace("\\ ", " ", StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace("\"", string.Empty, StringComparison.Ordinal)
            .Replace("'", string.Empty, StringComparison.Ordinal);
        text = Variable().Replace(text, m => Value(m, folders));
        text = Slashes().Replace(text, "/");
        text = DotSegment().Replace(text, string.Empty);
        return Repeat(text, MaxPasses, t => ParentSegment().Replace(t, string.Empty));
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

    private static string Joined(string arguments)
    {
        var parts = JoinArgument().Matches(arguments).Select(m => m.Value.Trim('"', '\'')).Where(p => !OptionName().IsMatch(p) && p.Length > 0);
        return "\"" + string.Join('/', parts) + "\"";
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
        return string.IsNullOrEmpty(value) ? match.Value : value;
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // "$($env:X)" in PowerShell.
    [GeneratedRegex(@"\$\(\s*(\$[\w:{}]+)\s*\)", Options, 1000)]
    private static partial Regex SubexpressionVariable();

    // Join-Path a b …, in parentheses or not; [IO.Path]::Combine(a, b, …) and os.path.join(a, b, …).
    [GeneratedRegex(@"(?:(?<open>\(\s*)?\bJoin-Path(?<args>(?>\s+(?:""[^""]*""|'[^']*'|[^\s();|&""'])+)+)(?(open)\s*\)?)|[\w.\[\]:]*(?:\bCombine|\bpath\.join)\((?<args>(?>(?:[^()]|\([^()]*\))*))\))", Options, 1000)]
    private static partial Regex JoinCall();

    [GeneratedRegex(@"""[^""]*""|'[^']*'|[^\s,""']+", Options, 1000)]
    private static partial Regex JoinArgument();

    [GeneratedRegex(@"\A-[a-z]+\z", Options)]
    private static partial Regex OptionName();

    [GeneratedRegex(@"\$\{?(?:env:)?(?<name>LOCALAPPDATA|APPDATA|USERPROFILE|HOME)\b\}?|%(?<name>LOCALAPPDATA|APPDATA|USERPROFILE)%|%HOMEDRIVE%%HOMEPATH%|(?<![^\s=:;|&(>])~(?=[\\/])", Options, 1000)]
    private static partial Regex Variable();

    [GeneratedRegex(@"[\\/]+", Options)]
    private static partial Regex Slashes();

    [GeneratedRegex(@"(?:/\.)+(?=[/\s;|&()<>,]|\z)", Options, 1000)]
    private static partial Regex DotSegment();

    [GeneratedRegex(@"/(?!\.\./)[^/\r\n;|&<>]+/\.\.(?=[/\s;|&()<>,]|\z)", Options, 1000)]
    private static partial Regex ParentSegment();
}
