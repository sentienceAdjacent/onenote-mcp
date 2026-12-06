using System.Globalization;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// The words of the write and read permission questions (AD-6, AD-21), shared by the Claude Code dialog and the in-chat
/// form, so both show the same text. Each first sentence holds only what the server worked out; every model-writable name
/// follows (5.6 follow-up). Names arrive already cleaned (<see cref="DialogText.Shown"/>). One click: nothing is typed
/// (Phill, Inbox, 2026-12-06).
/// </summary>
public static class PermissionWords
{
    /// <summary>The hour counts a read grant offers (Phill, 2026-11-07); other counts go through the CLI.</summary>
    public static IReadOnlyList<(int Hours, string Title)> HourChoices { get; } = [(1, "1 hour"), (8, "8 hours"), (24, "24 hours"), (168, "7 days")];

    /// <summary>The value of an <c>hours</c> choice: <c>hours:</c> and the count.</summary>
    public static string HoursValue(int hours) => string.Create(CultureInfo.InvariantCulture, $"{ReadGrantLifetimes.Hours}:{hours}");

    /// <summary>The title of the <c>once</c> choice, which names its window (AD-21).</summary>
    public static string OnceTitle(int minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"This section, for {minutes} minute{(minutes == 1 ? string.Empty : "s")}");

    public const string UntilRevokedTitle = "Until I revoke it";

    /// <summary>Every lifetime a read grant offers, as (value, title), narrowest first; <c>once</c> is the default.</summary>
    public static IReadOnlyList<(string Value, string Title)> LifetimeChoices(int onceMinutes) =>
    [
        (ReadGrantLifetimes.Once, OnceTitle(onceMinutes)),
        .. HourChoices.Select(c => (HoursValue(c.Hours), c.Title)),
        (ReadGrantLifetimes.UntilRevoked, UntilRevokedTitle),
    ];

    /// <summary>
    /// A chosen lifetime value read back: one of <see cref="LifetimeChoices"/>, else null. Never widened: a caller that gets
    /// null grants the narrowest lifetime or nothing.
    /// </summary>
    public static (ReadGrantLifetime Lifetime, int? Hours)? ParseLifetime(string? value)
    {
        if (value == ReadGrantLifetimes.Once)
        {
            return (ReadGrantLifetime.Once, null);
        }

        if (value == ReadGrantLifetimes.UntilRevoked)
        {
            return (ReadGrantLifetime.UntilRevoked, null);
        }

        foreach (var (hours, _) in HourChoices)
        {
            if (value == HoursValue(hours))
            {
                return (ReadGrantLifetime.Hours, hours);
            }
        }

        return null;
    }

    /// <summary>The write question (AD-6). <paramref name="no"/> names the refusing button: <c>Decline</c> in a dialog, <c>Deny</c> in the form.</summary>
    public static string Write(WriteGrantQuestion question, string no = "Decline")
    {
        ArgumentNullException.ThrowIfNull(question);
        var where = string.IsNullOrEmpty(question.NotebookPath) ? string.Empty : $" stored at {question.NotebookPath}";
        return $"Claude wants to write to a OneNote notebook{where}: to create and change pages in it. "
            + $"Its name is \"{question.NotebookName}\". "
            // A placeholder, never the name: a name holding $(...) would run in PowerShell inside double quotes.
            + "If you allow it, the permission lasts until you revoke it with " + GrantCli.Run("--revoke --write \"<notebook name>\"") + ". "
            + $"{no} to keep Claude from writing to it. Only you can grant this: the model can't.";
    }

    /// <summary>The read question (AD-21), with <see cref="Write"/>'s <paramref name="no"/>.</summary>
    public static string Read(GrantQuestion question, string no = "Decline")
    {
        ArgumentNullException.ThrowIfNull(question);
        var groups = question.SectionGroups.Count > 0
            ? $", it is in the section group {string.Join(" > ", question.SectionGroups.Select(g => $"\"{g}\""))}"
            : string.Empty;
        var notebook = string.IsNullOrEmpty(question.NotebookName) ? string.Empty : $", and the notebook's name is \"{question.NotebookName}\"";
        return "Claude wants to read a protected OneNote section (password-protected, or a copy under an export or backups folder). "
            + $"Its name is \"{question.SectionName}\"{groups}{notebook}. "
            + "To allow it, choose for how long. "
            + $"{no} to keep it private. Only you can grant this: the model can't.";
    }
}
