using System.Text;

namespace Checkme.Gateway.Accounts;

/// <summary>Where the browser goes after signing in: a path on this origin, never another site.</summary>
internal static class ReturnUrl
{
    /// <summary>
    /// <paramref name="value"/> when it is a path on this origin, else <c>/</c>. Browsers read <c>\</c> as <c>/</c>
    /// and drop tabs and line breaks, so <c>/\host</c> and <c>/(tab)/host</c> lead away just as <c>//host</c> does.
    /// </summary>
    public static string Local(string? value)
    {
        if (value is not ['/', ..] || value.StartsWith("//", StringComparison.Ordinal)
            || value.Contains('\\') || value.Any(char.IsControl))
        {
            return "/";
        }

        // A header holds ASCII only; the rest is percent-encoded, as a browser would.
        var encoded = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            encoded.Append(rune.IsAscii ? rune.ToString() : Uri.EscapeDataString(rune.ToString()));
        }

        return encoded.ToString();
    }
}
