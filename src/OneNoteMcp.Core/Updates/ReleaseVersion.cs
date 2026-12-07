using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace OneNoteMcp.Core.Updates;

/// <summary>
/// A release version, `v?MAJOR.MINOR.PATCH[-pre]` (#279), ordered by semver precedence: the numbers first, then a version
/// with a pre-release part sorts below the same version without one, and pre-release parts compare identifier by identifier
/// (numeric ones as numbers and below alphanumeric ones; a shorter run of equal identifiers sorts first). Build metadata
/// (`+...`) isn't accepted: no tag or `&lt;Version&gt;` of this project carries any.
/// </summary>
public sealed class ReleaseVersion : IComparable<ReleaseVersion>, IEquatable<ReleaseVersion>
{
    private readonly string[] pre;

    private ReleaseVersion(long major, long minor, long patch, string[] pre)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        this.pre = pre;
    }

    public long Major { get; }

    public long Minor { get; }

    public long Patch { get; }

    /// <summary>The pre-release part after the `-`, or null.</summary>
    public string? PreRelease => pre.Length == 0 ? null : string.Join('.', pre);

    public bool IsPreRelease => pre.Length > 0;

    /// <summary>Parses a tag or version; false for anything else, such as `latest`.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out ReleaseVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
        {
            s = s[1..];
        }

        string[] preParts = [];
        var dash = s.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            preParts = s[(dash + 1)..].Split('.');
            s = s[..dash];
            // Semver: a numeric identifier has no leading zero.
            if (preParts.Any(p => p.Length == 0 || !p.All(IsIdentifierChar) || (p.Length > 1 && p[0] == '0' && p.All(char.IsAsciiDigit))))
            {
                return false;
            }
        }

        var numbers = s.Split('.');
        if (numbers.Length != 3
            || !TryNumber(numbers[0], out var major)
            || !TryNumber(numbers[1], out var minor)
            || !TryNumber(numbers[2], out var patch))
        {
            return false;
        }

        version = new ReleaseVersion(major, minor, patch, preParts);
        return true;
    }

    public static ReleaseVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException("Not a release version.");

    private static bool IsIdentifierChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';

    private static bool TryNumber(string s, out long value)
    {
        value = 0;
        return s.Length > 0
            && s.All(char.IsAsciiDigit)
            && (s.Length == 1 || s[0] != '0')
            && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var c = Major.CompareTo(other.Major);
        if (c == 0)
        {
            c = Minor.CompareTo(other.Minor);
        }

        if (c == 0)
        {
            c = Patch.CompareTo(other.Patch);
        }

        return c != 0 ? c : ComparePre(pre, other.pre);
    }

    private static int ComparePre(string[] a, string[] b)
    {
        // No pre-release part ranks above any pre-release of the same version.
        if (a.Length == 0 || b.Length == 0)
        {
            return b.Length.CompareTo(a.Length);
        }

        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var aNumeric = TryNumber(a[i], out var an);
            var bNumeric = TryNumber(b[i], out var bn);
            var c = (aNumeric, bNumeric) switch
            {
                (true, true) => an.CompareTo(bn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a[i], b[i]),
            };
            if (c != 0)
            {
                return Math.Sign(c);
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    public bool Equals(ReleaseVersion? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is ReleaseVersion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}") + (IsPreRelease ? "-" + PreRelease : string.Empty);

    public static bool operator ==(ReleaseVersion? left, ReleaseVersion? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(ReleaseVersion? left, ReleaseVersion? right) => !(left == right);

    public static bool operator <(ReleaseVersion? left, ReleaseVersion? right) => left is null ? right is not null : left.CompareTo(right) < 0;

    public static bool operator >(ReleaseVersion? left, ReleaseVersion? right) => left is not null && left.CompareTo(right) > 0;

    public static bool operator <=(ReleaseVersion? left, ReleaseVersion? right) => !(left > right);

    public static bool operator >=(ReleaseVersion? left, ReleaseVersion? right) => !(left < right);
}
