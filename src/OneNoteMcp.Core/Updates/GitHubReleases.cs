using System.Text.Json;

namespace OneNoteMcp.Core.Updates;

/// <summary>
/// Reads GitHub's list-releases response (#279): an array of release objects, of which only `tag_name`, `prerelease` and
/// `draft` are kept. Pure: no I/O. An entry without a string `tag_name` is skipped; a missing flag reads as false.
/// </summary>
public static class GitHubReleases
{
    /// <summary>The releases in the response's order.</summary>
    /// <exception cref="ReleaseSourceException">The text isn't JSON, or isn't an array.</exception>
    public static IReadOnlyList<ReleaseInfo> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            // The parser's message can quote the response; report only that it wasn't JSON.
            throw new ReleaseSourceException("the response is not valid JSON", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new ReleaseSourceException("the response is not a list of releases");
            }

            var releases = new List<ReleaseInfo>();
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("tag_name", out var tag)
                    || tag.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                releases.Add(new ReleaseInfo(tag.GetString()!, Flag(entry, "prerelease"), Flag(entry, "draft")));
            }

            return releases.AsReadOnly();
        }
    }

    private static bool Flag(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
