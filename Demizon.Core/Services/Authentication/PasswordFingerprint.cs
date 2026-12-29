using System.Security.Cryptography;
using System.Text;

namespace Demizon.Core.Services.Authentication;

/// <summary>
/// Ties a session to the password it was opened with. The cookie and the JWT carry a shortened SHA-256
/// of the stored hash; the hash is salted, so the fingerprint changes with every password change.
/// </summary>
public static class PasswordFingerprint
{
    public const string ClaimType = "pwd";

    private const int Length = 16;

    public static string Compute(string passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)))[..Length];
}
