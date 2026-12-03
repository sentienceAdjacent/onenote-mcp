using System.Globalization;
using System.Text.RegularExpressions;

namespace OneNoteMcp.Xml;

/// <summary>
/// Backlog 60: an OE's <c>style</c> as CSS declarations, and how the read-back compares their values (AD-7). One place for
/// the rule, so the declaration compare, <c>side-local-style-duplicate</c> and the QuickStyleDef compare agree on colours.
/// </summary>
public static partial class CssStyle
{
    /// <summary>
    /// The declarations of <paramref name="style"/> in order, each property lower-case and listed once: a property listed twice
    /// keeps its last value, as in CSS, at its last place. Values are trimmed, and a <c>font-family</c> loses its quotes. Null
    /// when a declaration has no property or no colon, so the caller can compare the raw text instead.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>>? Parse(string style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var declarations = new List<KeyValuePair<string, string>>();
        foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                return null;
            }

            var property = declaration[..colon].Trim().ToLowerInvariant();
            if (property.Length == 0)
            {
                return null;
            }

            var value = declaration[(colon + 1)..].Trim();
            if (property == "font-family")
            {
                value = value.Trim('\'', '"');
            }

            declarations.RemoveAll(d => d.Key == property);
            declarations.Add(new(property, value));
        }

        return declarations;
    }

    /// <summary>
    /// Whether two CSS values are the same: colours by value when both are colours (<see cref="Rgb"/>), numbers with the same
    /// unit by number (<c>11pt</c> and <c>11.0pt</c>), anything else as text ignoring case.
    /// </summary>
    public static bool SameValue(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (Rgb(a) is { } x && Rgb(b) is { } y)
        {
            return x == y;
        }

        if (Measure(a) is { } m && Measure(b) is { } n && string.Equals(m.Unit, n.Unit, StringComparison.OrdinalIgnoreCase))
        {
            return m.Number == n.Number;
        }

        return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether two colours are the same: by value when both are colours (<see cref="Rgb"/>), else as text ignoring case, so
    /// <c>automatic</c> still matches <c>Automatic</c>.
    /// </summary>
    public static bool SameColour(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return Rgb(a) is { } x && Rgb(b) is { } y
            ? x == y
            : string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <paramref name="value"/> as <c>0xRRGGBB</c> when it is a colour: <c>#RRGGBB</c>, <c>#RGB</c>, <c>rgb()</c> or
    /// <c>rgba()</c> (0–255 or percentages), <c>hsl()</c> or <c>hsla()</c>, with no alpha or an alpha of 1, or one of the 148 CSS
    /// named colours; case ignored. Null otherwise (<c>automatic</c>, say).
    /// </summary>
    public static int? Rgb(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = value.Trim();
        if (text.StartsWith('#'))
        {
            var hex = text[1..];
            if (!hex.All(Uri.IsHexDigit))
            {
                return null;
            }

            return hex.Length switch
            {
                6 => int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                3 => int.Parse(string.Concat(hex.Select(c => new string(c, 2))), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                _ => null,
            };
        }

        if (ColourFunction().Match(text) is { Success: true } match)
        {
            return FunctionRgb(match.Groups[1].Value.ToUpperInvariant(), match.Groups[2].Value);
        }

        return Named.TryGetValue(text, out var rgb) ? rgb : null;
    }

    /// <summary>
    /// <c>rgb()</c>, <c>rgba()</c>, <c>hsl()</c> or <c>hsla()</c> arguments as <c>0xRRGGBB</c>: three parts split by commas or
    /// spaces, then an optional alpha after a comma or <c>/</c>. An alpha other than 1 (or 100%) isn't the same colour by value,
    /// so it is null and compares as text. Null for anything out of range or malformed.
    /// </summary>
    private static int? FunctionRgb(string function, string arguments)
    {
        var parts = arguments.Split([',', ' ', '\t', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is not (3 or 4))
        {
            return null;
        }

        if (parts.Length == 4 && (Fraction(parts[3]) is not { } alpha || alpha != 1))
        {
            return null;
        }

        if (function.StartsWith("RGB", StringComparison.Ordinal))
        {
            var channels = new int[3];
            for (var i = 0; i < 3; i++)
            {
                var part = parts[i];
                double? channel = part.EndsWith('%')
                    ? Number(part[..^1]) is { } percent && percent is >= 0 and <= 100 ? percent * 255 / 100 : null
                    : Number(part) is { } n && n is >= 0 and <= 255 ? n : null;
                if (channel is not { } c)
                {
                    return null;
                }

                channels[i] = (int)Math.Round(c, MidpointRounding.AwayFromZero);
            }

            return (channels[0] << 16) | (channels[1] << 8) | channels[2];
        }

        var hueText = parts[0].EndsWith("deg", StringComparison.OrdinalIgnoreCase) ? parts[0][..^3] : parts[0];
        if (Number(hueText) is not { } hue
            || !parts[1].EndsWith('%') || Number(parts[1][..^1]) is not { } saturation || saturation is < 0 or > 100
            || !parts[2].EndsWith('%') || Number(parts[2][..^1]) is not { } lightness || lightness is < 0 or > 100)
        {
            return null;
        }

        // CSS Color 4's hsl-to-rgb.
        double s = saturation / 100, l = lightness / 100, h = ((hue % 360) + 360) % 360;
        double Channel(double n)
        {
            var k = (n + (h / 30)) % 12;
            return l - (s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)));
        }

        int Byte(double v) => (int)Math.Round(v * 255, MidpointRounding.AwayFromZero);
        return (Byte(Channel(0)) << 16) | (Byte(Channel(8)) << 8) | Byte(Channel(4));
    }

    /// <summary>An alpha as a fraction: a number, or a percentage over 100.</summary>
    private static double? Fraction(string value) =>
        value.EndsWith('%') ? Number(value[..^1]) / 100 : Number(value);

    private static double? Number(string value) =>
        double.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static (double Number, string Unit)? Measure(string value)
    {
        var match = NumberAndUnit().Match(value.Trim());
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? (number, match.Groups[2].Value)
            : null;
    }

    [GeneratedRegex(@"^(rgba?|hsla?)\(([^()]*)\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ColourFunction();

    [GeneratedRegex(@"^([+-]?(?:\d+(?:\.\d*)?|\.\d+))([a-z%]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberAndUnit();

    /// <summary>The 148 CSS named colours (CSS Color Module Level 4), by name ignoring case.</summary>
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aliceblue"] = 0xF0F8FF,
        ["antiquewhite"] = 0xFAEBD7,
        ["aqua"] = 0x00FFFF,
        ["aquamarine"] = 0x7FFFD4,
        ["azure"] = 0xF0FFFF,
        ["beige"] = 0xF5F5DC,
        ["bisque"] = 0xFFE4C4,
        ["black"] = 0x000000,
        ["blanchedalmond"] = 0xFFEBCD,
        ["blue"] = 0x0000FF,
        ["blueviolet"] = 0x8A2BE2,
        ["brown"] = 0xA52A2A,
        ["burlywood"] = 0xDEB887,
        ["cadetblue"] = 0x5F9EA0,
        ["chartreuse"] = 0x7FFF00,
        ["chocolate"] = 0xD2691E,
        ["coral"] = 0xFF7F50,
        ["cornflowerblue"] = 0x6495ED,
        ["cornsilk"] = 0xFFF8DC,
        ["crimson"] = 0xDC143C,
        ["cyan"] = 0x00FFFF,
        ["darkblue"] = 0x00008B,
        ["darkcyan"] = 0x008B8B,
        ["darkgoldenrod"] = 0xB8860B,
        ["darkgray"] = 0xA9A9A9,
        ["darkgreen"] = 0x006400,
        ["darkgrey"] = 0xA9A9A9,
        ["darkkhaki"] = 0xBDB76B,
        ["darkmagenta"] = 0x8B008B,
        ["darkolivegreen"] = 0x556B2F,
        ["darkorange"] = 0xFF8C00,
        ["darkorchid"] = 0x9932CC,
        ["darkred"] = 0x8B0000,
        ["darksalmon"] = 0xE9967A,
        ["darkseagreen"] = 0x8FBC8F,
        ["darkslateblue"] = 0x483D8B,
        ["darkslategray"] = 0x2F4F4F,
        ["darkslategrey"] = 0x2F4F4F,
        ["darkturquoise"] = 0x00CED1,
        ["darkviolet"] = 0x9400D3,
        ["deeppink"] = 0xFF1493,
        ["deepskyblue"] = 0x00BFFF,
        ["dimgray"] = 0x696969,
        ["dimgrey"] = 0x696969,
        ["dodgerblue"] = 0x1E90FF,
        ["firebrick"] = 0xB22222,
        ["floralwhite"] = 0xFFFAF0,
        ["forestgreen"] = 0x228B22,
        ["fuchsia"] = 0xFF00FF,
        ["gainsboro"] = 0xDCDCDC,
        ["ghostwhite"] = 0xF8F8FF,
        ["gold"] = 0xFFD700,
        ["goldenrod"] = 0xDAA520,
        ["gray"] = 0x808080,
        ["green"] = 0x008000,
        ["greenyellow"] = 0xADFF2F,
        ["grey"] = 0x808080,
        ["honeydew"] = 0xF0FFF0,
        ["hotpink"] = 0xFF69B4,
        ["indianred"] = 0xCD5C5C,
        ["indigo"] = 0x4B0082,
        ["ivory"] = 0xFFFFF0,
        ["khaki"] = 0xF0E68C,
        ["lavender"] = 0xE6E6FA,
        ["lavenderblush"] = 0xFFF0F5,
        ["lawngreen"] = 0x7CFC00,
        ["lemonchiffon"] = 0xFFFACD,
        ["lightblue"] = 0xADD8E6,
        ["lightcoral"] = 0xF08080,
        ["lightcyan"] = 0xE0FFFF,
        ["lightgoldenrodyellow"] = 0xFAFAD2,
        ["lightgray"] = 0xD3D3D3,
        ["lightgreen"] = 0x90EE90,
        ["lightgrey"] = 0xD3D3D3,
        ["lightpink"] = 0xFFB6C1,
        ["lightsalmon"] = 0xFFA07A,
        ["lightseagreen"] = 0x20B2AA,
        ["lightskyblue"] = 0x87CEFA,
        ["lightslategray"] = 0x778899,
        ["lightslategrey"] = 0x778899,
        ["lightsteelblue"] = 0xB0C4DE,
        ["lightyellow"] = 0xFFFFE0,
        ["lime"] = 0x00FF00,
        ["limegreen"] = 0x32CD32,
        ["linen"] = 0xFAF0E6,
        ["magenta"] = 0xFF00FF,
        ["maroon"] = 0x800000,
        ["mediumaquamarine"] = 0x66CDAA,
        ["mediumblue"] = 0x0000CD,
        ["mediumorchid"] = 0xBA55D3,
        ["mediumpurple"] = 0x9370DB,
        ["mediumseagreen"] = 0x3CB371,
        ["mediumslateblue"] = 0x7B68EE,
        ["mediumspringgreen"] = 0x00FA9A,
        ["mediumturquoise"] = 0x48D1CC,
        ["mediumvioletred"] = 0xC71585,
        ["midnightblue"] = 0x191970,
        ["mintcream"] = 0xF5FFFA,
        ["mistyrose"] = 0xFFE4E1,
        ["moccasin"] = 0xFFE4B5,
        ["navajowhite"] = 0xFFDEAD,
        ["navy"] = 0x000080,
        ["oldlace"] = 0xFDF5E6,
        ["olive"] = 0x808000,
        ["olivedrab"] = 0x6B8E23,
        ["orange"] = 0xFFA500,
        ["orangered"] = 0xFF4500,
        ["orchid"] = 0xDA70D6,
        ["palegoldenrod"] = 0xEEE8AA,
        ["palegreen"] = 0x98FB98,
        ["paleturquoise"] = 0xAFEEEE,
        ["palevioletred"] = 0xDB7093,
        ["papayawhip"] = 0xFFEFD5,
        ["peachpuff"] = 0xFFDAB9,
        ["peru"] = 0xCD853F,
        ["pink"] = 0xFFC0CB,
        ["plum"] = 0xDDA0DD,
        ["powderblue"] = 0xB0E0E6,
        ["purple"] = 0x800080,
        ["rebeccapurple"] = 0x663399,
        ["red"] = 0xFF0000,
        ["rosybrown"] = 0xBC8F8F,
        ["royalblue"] = 0x4169E1,
        ["saddlebrown"] = 0x8B4513,
        ["salmon"] = 0xFA8072,
        ["sandybrown"] = 0xF4A460,
        ["seagreen"] = 0x2E8B57,
        ["seashell"] = 0xFFF5EE,
        ["sienna"] = 0xA0522D,
        ["silver"] = 0xC0C0C0,
        ["skyblue"] = 0x87CEEB,
        ["slateblue"] = 0x6A5ACD,
        ["slategray"] = 0x708090,
        ["slategrey"] = 0x708090,
        ["snow"] = 0xFFFAFA,
        ["springgreen"] = 0x00FF7F,
        ["steelblue"] = 0x4682B4,
        ["tan"] = 0xD2B48C,
        ["teal"] = 0x008080,
        ["thistle"] = 0xD8BFD8,
        ["tomato"] = 0xFF6347,
        ["turquoise"] = 0x40E0D0,
        ["violet"] = 0xEE82EE,
        ["wheat"] = 0xF5DEB3,
        ["white"] = 0xFFFFFF,
        ["whitesmoke"] = 0xF5F5F5,
        ["yellow"] = 0xFFFF00,
        ["yellowgreen"] = 0x9ACD32,
    };
}
