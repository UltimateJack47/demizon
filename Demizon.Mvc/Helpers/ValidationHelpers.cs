using System.Text.RegularExpressions;

namespace Demizon.Mvc.Helpers;

public static partial class ValidationHelpers
{
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$")]
    private static partial Regex EmailRegexGenerated();

    public static string? ValidateEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        return EmailRegexGenerated().IsMatch(email) ? null : "Neplatný formát e-mailu";
    }

    /// <summary>
    /// Applies to a password being set, never to signing in: members may still have a shorter one.
    /// The first admin's password is stricter, see <c>SeedAdminRequest</c>.
    /// </summary>
    public const int MinPasswordLength = 8;

    public static string? ValidateNewPassword(string? password) =>
        string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength
            ? $"Heslo musí mít alespoň {MinPasswordLength} znaků."
            : null;
}
