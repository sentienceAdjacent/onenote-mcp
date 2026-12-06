using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Core.Access;

/// <summary>
/// This process's <c>once</c> windows (AD-21), keyed by <see cref="GrantKeys.SectionKey"/>, with the lock that guards
/// them. Memory only: never written, never revoked; a window ends with its <see cref="ProtectedSectionGrant.ExpiresAt"/>
/// or the process. Beside them, the in-chat form's <c>once</c> windows from the approvals store (AD-6 Form route):
/// <paramref name="own"/> gives this process's own (an asker's), which count for access like the dialog's;
/// <paramref name="all"/> gives every process's, which count only where a grant must not be missed (the landing refusals)
/// and for <c>list_grants</c>.
/// </summary>
internal sealed class OnceWindows(
    Func<DateTimeOffset, IReadOnlyList<ProtectedSectionGrant>>? own = null,
    Func<DateTimeOffset, IReadOnlyList<ProtectedSectionGrant>>? all = null)
{
    private readonly Dictionary<string, ProtectedSectionGrant> windows = new(GrantKeys.Comparer);
    private readonly Lock gate = new();

    /// <summary>True when a window for <paramref name="key"/> is open at <paramref name="now"/>. An empty key never has one.</summary>
    internal bool IsOpen(string key, DateTimeOffset now)
    {
        if (key.Length == 0)
        {
            return false;
        }

        lock (gate)
        {
            if (windows.TryGetValue(key, out var window) && !window.IsExpired(now))
            {
                return true;
            }
        }

        return Own(now).Any(w => GrantKeys.Comparer.Equals(w.Key, key) && !w.IsExpired(now));
    }

    /// <summary>
    /// True when a window for <paramref name="key"/> was opened at or before <paramref name="at"/> and is still open then
    /// (backlog 9): a window opened, or reopened, after <paramref name="at"/> doesn't count. An empty key never has one.
    /// </summary>
    internal bool OpenedBy(string key, DateTimeOffset at)
    {
        if (key.Length == 0)
        {
            return false;
        }

        lock (gate)
        {
            if (windows.TryGetValue(key, out var window) && window.GrantedAt <= at && !window.IsExpired(at))
            {
                return true;
            }
        }

        return Own(at).Any(w => GrantKeys.Comparer.Equals(w.Key, key) && w.GrantedAt <= at && !w.IsExpired(at));
    }

    /// <summary>Opens <paramref name="window"/>, replacing any window for the same key.</summary>
    internal void Open(ProtectedSectionGrant window)
    {
        lock (gate)
        {
            windows[window.Key] = window;
        }
    }

    /// <summary>The windows that count for this process's access at <paramref name="now"/>: its own and its form ones. Expired ones are dropped.</summary>
    internal IReadOnlyList<ProtectedSectionGrant> Live(DateTimeOffset now) => [.. Memory(now), .. Own(now)];

    /// <summary>
    /// Every window known at <paramref name="now"/>: this process's, and every process's form windows, for the landing
    /// refusals and <c>list_grants</c>. Never for access.
    /// </summary>
    internal IReadOnlyList<ProtectedSectionGrant> LiveEverywhere(DateTimeOffset now) =>
        [.. Memory(now), .. (all?.Invoke(now) ?? []).Where(w => !w.IsExpired(now))];

    private List<ProtectedSectionGrant> Memory(DateTimeOffset now)
    {
        lock (gate)
        {
            foreach (var key in windows.Where(w => w.Value.IsExpired(now)).Select(w => w.Key).ToList())
            {
                windows.Remove(key);
            }

            return [.. windows.Values];
        }
    }

    private IEnumerable<ProtectedSectionGrant> Own(DateTimeOffset now) => (own?.Invoke(now) ?? []).Where(w => !w.IsExpired(now));
}
