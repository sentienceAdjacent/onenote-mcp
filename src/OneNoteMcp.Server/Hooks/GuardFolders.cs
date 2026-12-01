using OneNoteMcp.Server.Cli;

namespace OneNoteMcp.Server.Hooks;

/// <summary>The Windows folders <see cref="JournalGuard"/> works from; tests pass made-up ones, so no check looks at the real user's.</summary>
public sealed record GuardFolders(string LocalAppData, string AppData, string UserProfile, IReadOnlyList<string> SystemFolders)
{
    /// <summary>This user's folders.</summary>
    public static GuardFolders ForThisUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        UninstallPaths.DefaultSystemFolders());
}
