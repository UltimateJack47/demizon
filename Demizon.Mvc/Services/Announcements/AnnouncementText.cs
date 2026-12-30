using System.Text.RegularExpressions;

namespace Demizon.Mvc.Services.Announcements;

/// <param name="IsLink"><paramref name="Text"/> is an address to open.</param>
public sealed record AnnouncementTextPart(string Text, bool IsLink);

/// <summary>
/// Decides what is a link in the plain text of an announcement. The phone has the same rule
/// (<c>demizon_flutter/lib/core/text_links.dart</c>), change both:
/// <list type="bullet">
/// <item>only <c>http://</c> and <c>https://</c>, the address ends at a space, a quotation mark or an angle bracket,</item>
/// <item>punctuation and brackets at the end do not belong to it, except a <c>)</c> that has its opening one
/// inside the address (<c>…/Verbuňk_(tanec)</c>).</item>
/// </list>
/// </summary>
public static partial class AnnouncementText
{
    private const string Trailing = ".,;:!?…'’»)]}";

    // Not \b: it would take "č" as a letter, the phone does not.
    [GeneratedRegex("(?<![A-Za-z0-9_])https?://[^\\s<>\"„“”]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    /// <summary>The parts put together always give the original text.</summary>
    public static IReadOnlyList<AnnouncementTextPart> Split(string text)
    {
        var parts = new List<AnnouncementTextPart>();
        var end = 0;
        foreach (Match match in Address().Matches(text))
        {
            var address = TrimEnd(match.Value);
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
                continue;

            if (match.Index > end)
                parts.Add(new AnnouncementTextPart(text[end..match.Index], false));
            parts.Add(new AnnouncementTextPart(address, true));
            end = match.Index + address.Length;
        }

        if (end < text.Length)
            parts.Add(new AnnouncementTextPart(text[end..], false));
        return parts;
    }

    private static string TrimEnd(string address)
    {
        while (address.Length > 0 && Trailing.Contains(address[^1]))
        {
            if (address[^1] == ')' && address.Count(c => c == ')') <= address.Count(c => c == '('))
                break;
            address = address[..^1];
        }

        return address;
    }
}
