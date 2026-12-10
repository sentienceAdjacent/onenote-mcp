using OneNoteMcp.Core.Access;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// #337 (Phill, 2026-12-10): a file path a tool takes from the model that leans on the shell to mean something is refused
/// before anything else, since the server never expands it and must never guess: a path starting with <c>~</c>, or holding an
/// environment variable as cmd (<c>%NAME%</c>), PowerShell (<c>$env:</c>, <c>${env:</c>) or a shell (a leading <c>$HOME</c> or
/// <c>${HOME}</c>) writes it. A <c>%</c> pair around a hex pair (<c>%C3%A9</c>, <c>%20</c>: URL escapes) is not a variable,
/// and a <c>~</c> anywhere but first (an 8.3 short name, <c>PROGRA~1</c>) is an ordinary character. The refusal is
/// <see cref="ErrorCode.InvalidArgument"/>, not retryable; its <c>userAction</c> tells Claude to ask the user which folder they
/// meant and gives the full paths of their Downloads, Desktop and Documents folders.
/// </summary>
public static class FilePathText
{
    /// <summary>The user's known folders the advice names; a test's made-up ones when set, else this user's real ones.</summary>
    internal static Func<(string? Downloads, string? Desktop, string? Documents)> KnownFolders { get; set; } = ThisUsersFolders;

    /// <summary>True when <paramref name="raw"/> starts with <c>~</c> or holds an environment variable (see the class summary).</summary>
    public static bool UsesShellShorthand(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        var text = raw.TrimStart();
        if (text.StartsWith('~')
            || text.Contains("$env:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("${env:", StringComparison.OrdinalIgnoreCase)
            || StartsWithHome(text))
        {
            return true;
        }

        for (var start = text.IndexOf('%', StringComparison.Ordinal); start >= 0; start = text.IndexOf('%', start + 1))
        {
            var end = text.IndexOf('%', start + 1);
            if (end < 0)
            {
                break;
            }

            if (IsVariableName(text.AsSpan(start + 1, end - start - 1)))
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

    private static bool StartsWithHome(string text)
    {
        foreach (var prefix in new[] { "$HOME", "${HOME}" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (text.Length == prefix.Length || text[prefix.Length] is '\\' or '/'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A cmd variable's name: a letter or underscore, then letters, digits, underscores or parentheses; never a hex pair.</summary>
    private static bool IsVariableName(ReadOnlySpan<char> name)
    {
        if (name.Length == 0 || !(char.IsAsciiLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        if (name.Length == 2 && char.IsAsciiHexDigit(name[0]) && char.IsAsciiHexDigit(name[1]))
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
