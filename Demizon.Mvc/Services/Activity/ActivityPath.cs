using System.Text.RegularExpressions;
using Demizon.Core.Services.Costume;

namespace Demizon.Mvc.Services.Activity;

/// <summary>
/// Path of a page or a request that is safe to store. A token in the path stays a <c>{token}</c>: from route
/// parameters only numbers and the values listed here are readable.
/// </summary>
public static partial class ActivityPath
{
    /// <summary>
    /// Inventory code of a costume, printed on its label. The phone sends whatever it has scanned, a QR code of a payment or
    /// a Wi-Fi password too, so only a value in the format of a code is stored.
    /// </summary>
    private const string CostumeCode = "code";

    /// <summary>The shortest token the application issues, the QR code of a member, has 16 characters.</summary>
    private const int LongestReadableSegment = 15;

    public static string Describe(RouteEndpoint? endpoint, IReadOnlyDictionary<string, object?>? values, string? path)
    {
        var template = endpoint?.RoutePattern.RawText;
        // The fallback to Blazor matches every unknown address.
        return string.IsNullOrEmpty(template) || template.StartsWith("{*", StringComparison.Ordinal)
            ? DescribeUnknown(path)
            : Describe(template, values);
    }

    public static string Describe(string template, IReadOnlyDictionary<string, object?>? values) =>
        "/" + Parameter().Replace(template.TrimStart('/'), match =>
        {
            var name = match.Groups["name"].Value;
            var value = values?.GetValueOrDefault(name)?.ToString();
            var isReadable = value is not null && (long.TryParse(value, out _)
                || name.Equals(CostumeCode, StringComparison.OrdinalIgnoreCase) && CostumeCodes.Validate(value) is null);
            return isReadable ? value! : $"{{{name}}}";
        });

    /// <summary>No route matched, so nothing says where a token may be. Long segments are left out.</summary>
    public static string DescribeUnknown(string? path) => string.Join('/', (path ?? "/").Split('/')
        .Select(segment => segment.Length > LongestReadableSegment ? "…" : segment));

    /// <summary>
    /// Keeps only the server of every address in the text. A link in an announcement shows its whole address, and that may
    /// carry the password of a meeting.
    /// </summary>
    public static string ShortenAddresses(string text) => Address().Replace(text, "$1$2");

    [GeneratedRegex(@"(https?://)(?:[^\s/?#]*@)?([^\s/?#]+)\S*", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)[^}]*\}")]
    private static partial Regex Parameter();
}
