using Microsoft.Win32;

namespace OneNoteMcp.Com.DarkMode;

/// <summary>
/// The three registry values AD-7's page-background switch reads, and the one it writes (backlog 59). Faked in unit tests
/// (AD-16): no test writes the real registry.
/// </summary>
public interface IDarkModeRegistry
{
    /// <summary>Office's theme, <c>HKCU\Software\Microsoft\Office\16.0\Common\UI Theme</c>; null when missing or unreadable.</summary>
    int? OfficeTheme();

    /// <summary>Windows' <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme</c>; null when missing or unreadable.</summary>
    int? AppsUseLightTheme();

    /// <summary>
    /// OneNote's <c>HKCU\Software\Microsoft\Office\16.0\OneNote\General\DarkModeCanvasLightsOn</c>: null when it is missing.
    /// Throws when it can't be read, or isn't a DWORD.
    /// </summary>
    int? CanvasLightsOn();

    /// <summary>Writes <c>DarkModeCanvasLightsOn</c> as a DWORD. Throws when it can't.</summary>
    void SetCanvasLightsOn(int value);

    /// <summary>Deletes <c>DarkModeCanvasLightsOn</c>; nothing when it is already missing. Throws when it can't.</summary>
    void DeleteCanvasLightsOn();
}

/// <summary>The current user's registry, through <see cref="Registry.CurrentUser"/>.</summary>
public sealed class DarkModeRegistry : IDarkModeRegistry
{
    internal const string ThemeKey = @"Software\Microsoft\Office\16.0\Common";
    internal const string ThemeValue = "UI Theme";
    internal const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    internal const string AppsUseLightThemeValue = "AppsUseLightTheme";
    internal const string CanvasKey = @"Software\Microsoft\Office\16.0\OneNote\General";
    internal const string CanvasValue = "DarkModeCanvasLightsOn";

    public int? OfficeTheme() => ReadDword(ThemeKey, ThemeValue);

    public int? AppsUseLightTheme() => ReadDword(PersonalizeKey, AppsUseLightThemeValue);

    public int? CanvasLightsOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(CanvasKey, writable: false);
        return key?.GetValue(CanvasValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
        {
            null => null,
            int value => value,
            _ => throw new InvalidDataException("DarkModeCanvasLightsOn isn't a DWORD."),
        };
    }

    public void SetCanvasLightsOn(int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(CanvasKey, writable: true);
        key.SetValue(CanvasValue, value, RegistryValueKind.DWord);
    }

    public void DeleteCanvasLightsOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(CanvasKey, writable: true);
        key?.DeleteValue(CanvasValue, throwOnMissingValue: false);
    }

    /// <summary>A DWORD value, or null when it is missing, of another kind, or can't be read: AD-7 counts doubt as light.</summary>
    private static int? ReadDword(string keyPath, string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as int?;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
