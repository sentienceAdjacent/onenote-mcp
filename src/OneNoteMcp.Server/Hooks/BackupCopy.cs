using System.Text.RegularExpressions;
using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Server.Hooks;

/// <summary>
/// Recognises the one shell command <see cref="JournalGuard"/> lets name the journal (Phill, 2026-12-01, backlog 41): a lone
/// copy of one file to one place. It fails closed: the whole command must be plain tokens separated by spaces, each bare
/// or wholly quoted, of characters no shell treats as special, so chaining, pipes, redirects, substitution, variables,
/// wildcards, braces and escapes can't appear at all. Every option is refused but PowerShell's <c>-Path</c>,
/// <c>-LiteralPath</c> and <c>-Destination</c>, spelled out, once each.
/// </summary>
public static partial class BackupCopy
{
    private static readonly HashSet<string> CopyItem = new(StringComparer.OrdinalIgnoreCase) { "Copy-Item", "cp", "copy", "cpi" };

    /// <summary>The source and target of a lone plain copy, as full local paths; false for any other command.</summary>
    public static bool TryParse(string tool, string command, out string source, out string target)
    {
        ArgumentNullException.ThrowIfNull(command);
        source = target = string.Empty;
        var powerShell = tool == "PowerShell";
        if (!PlainCommand().IsMatch(command))
        {
            return false;
        }

        var tokens = Token().Matches(command).Select(m => m.Value).ToList();
        var verb = tokens[0];
        if (powerShell ? !CopyItem.Contains(verb) : verb != "cp")
        {
            return false;
        }

        string? from = null, to = null;
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var option = token.StartsWith('-') ? token.ToUpperInvariant() : null;
            if (option is not null && (!powerShell || ++i >= tokens.Count))
            {
                return false;
            }

            if (Operand(option is null ? token : tokens[i], powerShell) is not { } path)
            {
                return false;
            }

            switch (option)
            {
                case "-PATH" or "-LITERALPATH" when from is null:
                    from = path;
                    break;
                case "-DESTINATION" when to is null:
                    to = path;
                    break;
                case null when from is null:
                    from = path;
                    break;
                case null when to is null:
                    to = path;
                    break;
                default:
                    return false;
            }
        }

        (source, target) = (from ?? string.Empty, to ?? string.Empty);
        return from is not null && to is not null;
    }

    /// <summary>
    /// True when a copy of <paramref name="name"/> to <paramref name="target"/> makes a new file on a local drive, outside
    /// what <paramref name="isProtected"/> names, links along the way resolved. An existing file is refused: it may be a
    /// hard link to a journal entry.
    /// </summary>
    public static bool IsSafeTarget(string target, string name, Func<string, bool> isProtected)
    {
        ArgumentNullException.ThrowIfNull(isProtected);
        foreach (var path in new[] { target, Path.Combine(target, name) })
        {
            if (Canonical(path) is not { } canonical || !IsLocalDrive(canonical) || isProtected(path) || isProtected(canonical) || File.Exists(canonical))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary><paramref name="path"/> with its links resolved, or null for a network or device path or one that can't be resolved.</summary>
    public static string? Canonical(string path) =>
        FilePathGate.Canonical(path, out _) is { } canonical ? Path.TrimEndingDirectorySeparator(canonical) : null;

    private static bool IsLocalDrive(string path)
    {
        try
        {
            return new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>One operand as a full local path, or null: it must be <c>X:\…</c> (or Git Bash's <c>/x/…</c>), with no part Windows would read another way.</summary>
    private static string? Operand(string token, bool powerShell)
    {
        var quote = token[0] is '"' or '\'' ? token[0] : '\0';
        var text = quote == '\0' ? token : token[1..^1];

        // Bash: a bare backslash escapes, and inside double quotes it can too; "C:\a\b" is literal there, "C:\\a" and "C:\a\" aren't.
        if (!powerShell && quote != '\'' && text.Contains('\\')
            && (quote == '\0' || text.Contains(@"\\", StringComparison.Ordinal) || text.EndsWith('\\')))
        {
            return null;
        }

        if (!powerShell && GitBashDrive().Match(text) is { Success: true } drive)
        {
            text = drive.Groups[1].Value + ":/" + text[drive.Length..];
        }

        if (!DrivePath().IsMatch(text))
        {
            return null;
        }

        var segments = text[3..].Split('\\', '/');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0 ? i != segments.Length - 1 : segment[^1] is '.' or ' ' || DeviceName().IsMatch(segment))
            {
                return null;
            }
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(text));
    }

    // Letters, digits and _ . : \ / - + are literal in both shells; spaces, parentheses and commas only in quotes. Other
    // Unicode punctuation is out: PowerShell reads curly quotes and dashes as their ASCII forms.
    private const string TokenPattern = @"(?:[\p{L}\p{Nd}_.:\\/+-]+|""[\p{L}\p{Nd}_.:\\/+(), -]+""|'[\p{L}\p{Nd}_.:\\/+(), -]+')";

    [GeneratedRegex(@"\A" + TokenPattern + "(?: +" + TokenPattern + @")+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainCommand();

    [GeneratedRegex(TokenPattern, RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    [GeneratedRegex(@"\A/([A-Za-z])/", RegexOptions.CultureInvariant)]
    private static partial Regex GitBashDrive();

    // A drive, its root, and no further colon (a drive-relative path, or an alternate data stream).
    [GeneratedRegex(@"\A[A-Za-z]:[\\/][^:]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePath();

    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM\d|LPT\d)(?:\z|[. ])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();
}
