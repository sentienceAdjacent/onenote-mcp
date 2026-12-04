using Xunit;

namespace OneNoteMcp.Integration;

/// <summary>
/// A node's <c>lastModifiedTime</c> once it has held still: the basis a live probe passes to a date-checked write. OneNote
/// can still move a node's date a few seconds after a write returns (backlog 56, live 2026-12-02: a 3 s jump on a recycled
/// section), so a basis read straight after a write can be refused as stale.
/// </summary>
internal static class SettledDate
{
    /// <summary>
    /// Reads the date every 500 ms until it has held still for 4 s, and returns it; the test fails when it doesn't settle
    /// within 10 s.
    /// </summary>
    public static async Task<string> WaitAsync(Func<Task<string>> read, string id, CancellationToken ct)
    {
        var settle = TimeSpan.FromSeconds(4);
        var giveUp = System.Diagnostics.Stopwatch.StartNew();
        var still = System.Diagnostics.Stopwatch.StartNew();
        var date = await read();
        while (still.Elapsed < settle)
        {
            if (giveUp.Elapsed >= TimeSpan.FromSeconds(10))
            {
                Assert.Fail($"The date never settled: {id}'s lastModifiedTime didn't hold still for {settle.TotalSeconds} s within 10 s (last read {date}).");
            }

            await Task.Delay(500, ct);
            var again = await read();
            if (again != date)
            {
                date = again;
                still.Restart();
            }
        }

        return date;
    }
}
