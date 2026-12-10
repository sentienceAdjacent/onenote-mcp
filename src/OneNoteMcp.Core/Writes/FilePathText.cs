using OneNoteMcp.Core.Access;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// #337 (Phill, 2026-12-10): a file path a tool takes from the model that leans on the shell to mean something is refused
/// before anything else, since the server never expands it and must never guess: a leading <c>~</c>, a <c>$</c> variable at
/// the start of the path or of a segment (<c>$HOME</c>, <c>$env:</c>, <c>${env:…}</c>, <c>$(HOME)</c>), or a cmd variable
/// (<c>%NAME%</c>), by the rules on <see cref="UsesShellShorthand"/>. URL escapes (<c>%C3%A9</c>, <c>%20</c>) and 8.3 short
/// names (<c>PROGRA~1</c>) are ordinary. The refusal is <see cref="ErrorCode.InvalidArgument"/>, not retryable; its
/// <c>userAction</c> tells Claude to ask the user which folder they meant and gives the full paths of their Downloads,
/// Desktop and Documents folders.
/// </summary>
public static class FilePathText
{
    /// <summary>The user's known folders the advice names; a test's made-up ones when set, else this user's real ones.</summary>
    internal static Func<(string? Downloads, string? Desktop, string? Documents)> KnownFolders { get; set; } = ThisUsersFolders;

    /// <summary>
    /// True when <paramref name="raw"/> leans on a shell to mean something (the class summary), by these rules:
    /// <list type="bullet">
    /// <item><c>~</c> as the path's first character, or as the whole first segment after a leading <c>.\</c>, <c>./</c>,
    /// <c>\</c> or <c>/</c>.</item>
    /// <item><c>$</c> followed by a letter, <c>{</c> or <c>(</c> at the start of the path or of any segment
    /// (<c>$USERPROFILE</c>, <c>$env:</c>, <c>${env:…}</c>, <c>$(HOME)</c>, <c>C:\Users\$USERNAME\…</c>). Windows' own
    /// <c>$Recycle.Bin</c> is refused too: no tool needs a path inside it (the review of 8be02c8). A <c>$</c> after the start of
    /// a segment (<c>C$</c>, an admin share) is ordinary.</item>
    /// <item><c>%NAME%</c>: first every <c>%XX</c> hex escape is consumed, left to right (<c>R%C3%A9sum%C3%A9.pdf</c> is a URL
    /// escape, not a variable); then a <c>%NAME%</c> in what remains is refused when NAME starts with a letter and goes on with
    /// letters, digits, underscores or parentheses (<c>%USERPROFILE%</c>, <c>%ProgramFiles(x86)%</c>). Before that, a
    /// <c>%NAME%</c> naming a variable defined in this process's environment is refused whatever its letters, so an escape
    /// can't hide one. So <c>100%_done%.pdf</c> passes (<c>_done</c> isn't letter-first and isn't defined), and cmd's dynamic
    /// variables whose names start with two hex digits (<c>%DATE%</c>, <c>%CD%</c>) aren't caught: accepted, they aren't in the
    /// environment block and name no folder of the user's.</item>
    /// </list>
    /// An 8.3 short name (<c>PROGRA~1</c>) is ordinary.
    /// </summary>
    public static bool UsesShellShorthand(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        var text = raw.TrimStart();
        if (text.StartsWith('~') || TildeFirstSegment(text))
        {
            return true;
        }

        foreach (var segment in text.Split('\\', '/'))
        {
            if (segment.Length >= 2 && segment[0] == '$' && (char.IsAsciiLetter(segment[1]) || segment[1] is '{' or '('))
            {
                return true;
            }
        }

        return DefinedVariable(text) || LetterFirstVariable(WithoutHexEscapes(text));
    }

    private static bool TildeFirstSegment(string text)
    {
        foreach (var lead in new[] { ".\\", "./", "\\", "/" })
        {
            if (text.StartsWith(lead, StringComparison.Ordinal))
            {
                var rest = text[lead.Length..];
                var end = rest.IndexOfAny(['\\', '/']);
                return (end < 0 ? rest : rest[..end]) == "~";
            }
        }

        return false;
    }

    /// <summary>A <c>%NAME%</c> whose NAME is set in this process's environment.</summary>
    private static bool DefinedVariable(string text)
    {
        for (var start = text.IndexOf('%', StringComparison.Ordinal); start >= 0; start = text.IndexOf('%', start + 1))
        {
            var end = text.IndexOf('%', start + 1);
            if (end < 0)
            {
                break;
            }

            // cmd's substring and replace forms (%NAME:~0,10%, %NAME:a=b%) expand NAME too.
            var name = text[(start + 1)..end];
            name = name.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 ? name[..colon] : name;
            if (name.Length > 0 && !name.Contains('\\') && !name.Contains('/') && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><paramref name="text"/> with every <c>%XX</c> (two hex digits) removed, left to right.</summary>
    private static string WithoutHexEscapes(string text)
    {
        var kept = new System.Text.StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 2 < text.Length && char.IsAsciiHexDigit(text[i + 1]) && char.IsAsciiHexDigit(text[i + 2]))
            {
                i += 2;
                continue;
            }

            kept.Append(text[i]);
        }

        return kept.ToString();
    }

    /// <summary>A <c>%NAME%</c> whose NAME starts with a letter, then letters, digits, underscores or parentheses.</summary>
    private static bool LetterFirstVariable(string text)
    {
        for (var start = text.IndexOf('%', StringComparison.Ordinal); start >= 0; start = text.IndexOf('%', start + 1))
        {
            var end = text.IndexOf('%', start + 1);
            if (end < 0)
            {
                break;
            }

            var name = text.AsSpan(start + 1, end - start - 1);
            if (name.IndexOf(':') is var colon and > 0)
            {
                name = name[..colon];
            }

            if (IsVariableName(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Throws the refusal when <paramref name="raw"/>, the argument <paramref name="argument"/>, uses <c>~</c> or an environment
    /// variable; <paramref name="nothing"/> says what didn't happen ("nothing was exported").
    /// </summary>
    public static void Refuse(string? raw, string argument, string nothing)
    {
        if (UsesShellShorthand(raw))
        {
            throw Refusal(argument, nothing);
        }
    }

    /// <summary>The refusal for the argument <paramref name="argument"/>.</summary>
    public static OneNoteException Refusal(string argument, string nothing) => new(
        ErrorCode.InvalidArgument,
        $"The argument {argument} starts with '~' or holds an environment variable, which the server never expands, so {nothing}.",
        userAction: UserAction(),
        retryable: false);

    /// <summary>What to do: ask the user, never guess; with the full paths of their known folders that could be read.</summary>
    public static string UserAction()
    {
        var (downloads, desktop, documents) = KnownFolders();
        var known = new List<string>();
        if (!string.IsNullOrEmpty(downloads))
        {
            known.Add($"their Downloads folder is {downloads}");
        }

        if (!string.IsNullOrEmpty(desktop))
        {
            known.Add($"their Desktop is {desktop}");
        }

        if (!string.IsNullOrEmpty(documents))
        {
            known.Add($"their Documents folder is {documents}");
        }

        return "This path uses '~' or an environment variable, which the server never expands. Ask the user which folder they meant, "
            + "and retry with its full path; don't guess."
            + (known.Count == 0 ? string.Empty : " On this PC " + string.Join(", ", known) + ".");
    }

    /// <summary>A variable name as the refusal reads it: a letter, then letters, digits, underscores or parentheses.</summary>
    private static bool IsVariableName(ReadOnlySpan<char> name)
    {
        if (name.Length == 0 || !char.IsAsciiLetter(name[0]))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '(' or ')'))
            {
                return false;
            }
        }

        return true;
    }

    private static (string? Downloads, string? Desktop, string? Documents) ThisUsersFolders()
    {
        static string? Special(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder) is { Length: > 0 } path ? path : null;
        return (KnownFolderPaths.Get(KnownFolderPaths.Downloads), Special(Environment.SpecialFolder.DesktopDirectory), Special(Environment.SpecialFolder.MyDocuments));
    }
}
