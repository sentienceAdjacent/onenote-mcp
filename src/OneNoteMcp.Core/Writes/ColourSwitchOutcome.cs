using OneNoteMcp.Core.Results;

namespace OneNoteMcp.Core.Writes;

/// <summary>
/// What AD-7's page-background switch ("Colours kept on a dark page background", backlog 59) did around one
/// <c>UpdatePageContent</c> call that returned. The gateway returns it with the call, never through shared state, because
/// two tool calls share one gateway. <see cref="None"/> means no switch was made and no warning is due (the background wasn't
/// dark, or the setting is off); <see cref="SwitchDone"/> means the switch was made and put back, so the colours sent were
/// kept and AD-11's redraw bounce is due (backlog 62). A call that fails returns an error instead, and a failed put-back
/// after it is only logged.
/// </summary>
[Flags]
public enum ColourSwitchOutcome
{
    /// <summary>No switch was needed (or the setting is off), and nothing to warn about.</summary>
    None = 0,

    /// <summary>
    /// The background is dark but wasn't switched for this call: the value or the crash marker couldn't be written, or
    /// another live server process's marker was found. OneNote may have changed some colours the write sent.
    /// </summary>
    ColoursMayChange = 1,

    /// <summary>
    /// The value couldn't be put back after the call (or a switch left by an earlier call still couldn't be), so OneNote's
    /// page background may stay light. The marker stays, and the put-back is tried again before the next call.
    /// </summary>
    PageBackgroundLeftLight = 2,

    /// <summary>
    /// The background was switched to light for this call and put back after it returned (backlog 62): OneNote may draw the
    /// written page white while a window shows it, so <c>update_page_content</c> runs AD-11's redraw bounce. No warning.
    /// </summary>
    SwitchDone = 4,
}

/// <summary>Turns a <see cref="ColourSwitchOutcome"/> into the result's warnings (AD-9). They name no colour, value or page content.</summary>
public static class ColourSwitchWarnings
{
    /// <summary><c>coloursMayChange</c>'s userAction.</summary>
    public const string ColoursMayChangeUserAction =
        "Tell the user that OneNote may have stored some colours on the page differently from those sent, because its page background is dark. "
        + "They can switch OneNote's page background to light (View › Switch Background) before asking for the write again, and switch it back afterwards.";

    /// <summary><c>pageBackgroundLeftLight</c>'s userAction.</summary>
    public const string PageBackgroundLeftLightUserAction =
        "Tell the user that OneNote's page background may now be light. They can switch it back in OneNote (View › Switch Background). "
        + "The server tries to put it back again before its next page write, for up to 10 minutes.";

    /// <summary>The warnings for <paramref name="outcome"/>, each code at most once, in a fixed order; <see cref="ColourSwitchOutcome.SwitchDone"/> gives none.</summary>
    public static IReadOnlyList<ToolWarning> For(ColourSwitchOutcome outcome)
    {
        var warnings = new List<ToolWarning>();
        if (outcome.HasFlag(ColourSwitchOutcome.ColoursMayChange))
        {
            warnings.Add(new ToolWarning(
                ToolWarnings.ColoursMayChange,
                "OneNote's page background is dark, and it couldn't be switched to light for this write, so OneNote may have changed some colours the write sent.",
                ColoursMayChangeUserAction));
        }

        if (outcome.HasFlag(ColourSwitchOutcome.PageBackgroundLeftLight))
        {
            warnings.Add(new ToolWarning(
                ToolWarnings.PageBackgroundLeftLight,
                "The write went through, but OneNote's page background, switched to light for it, couldn't be switched back, so it may stay light.",
                PageBackgroundLeftLightUserAction));
        }

        return warnings;
    }
}
